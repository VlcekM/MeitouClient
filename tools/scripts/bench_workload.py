"""Read aggregate workload counters from an operator's local dashboard, or an isolated benchmark server."""
import argparse
import base64
import http.client
import json
import math
import os
import statistics
import sys
import time

# Only these scalar values leave the sampler. No commands, identities, names, chat or raw positions.
GAUGES = {
    "characters": "simulated stepped near middle far dormant held",
    "world": "zones towns squads buildings items",
    "activity": ("playerCharacters playerSquads soloSquads largestSquad playerZones busiestZone assignedJobs activeJobs "
                 "machines operatedMachines craftQueues queuedCrafts combatParticipants combatEncounters"),
    "network": "players seated bytesPerSecond",
    "tick": "targetRate speed threads effectiveSpeed",
    "process": "workingSet heap cores allocatedPerSecond gcPause",
}
COUNTERS = ("commands refused move combat production construction inventory trade selection other moveShort moveMedium "
            "moveLong moveUnknown viewChanges interestChanges joins reconnects disconnects pathRequests").split()
MATCH = ("simulated stepped zones towns squads buildings playerCharacters playerSquads soloSquads largestSquad playerZones "
         "busiestZone assignedJobs activeJobs machines operatedMachines craftQueues queuedCrafts combatParticipants "
         "combatEncounters players seated targetRate speed").split()
# The runner holds every measured seat open. Report churn alongside the steady-state comparison.
CHURN = ("joinsPerSecond", "reconnectsPerSecond", "disconnectsPerSecond")
MATCH += [key + "PerSecond" for key in COUNTERS if key not in ("refused", "moveUnknown") and key + "PerSecond" not in CHURN]
PHASES = {"slow world": "slowWorldMs", "schedule": "scheduleMs", "publish": "publishMs"}


def number(value):
    return type(value) in (float, int) and math.isfinite(value)


def admin_request(port, password, path, command=None):
    """No proxies, redirects or user-provided hosts. The capture-only entry point never issues a POST."""
    auth = base64.b64encode(("admin:" + password).encode()).decode()
    headers = {"Authorization": "Basic " + auth, "X-Meitou": "admin", "Content-Type": "application/json"}
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=120 if command and command.startswith("save ") else 15)
    try:
        if command is None:
            conn.request("GET", path, headers=headers)
        else:
            conn.request("POST", path, json.dumps(command), headers)
        resp = conn.getresponse()
        if resp.status == 204 and path == "/api/live":
            return None
        if resp.status != 200:
            raise RuntimeError(f"Local admin HTTP {resp.status}")
        raw = resp.read().decode()
        return raw if command is not None else json.loads(raw)
    finally:
        conn.close()


class Workload:
    def __init__(self):
        self.rows = []
        self.previous = None
        self.totals = {}
        self.durations = {}

    def add(self, data):
        if not data or not data.get("characters") or data["tick"].get("paused"):
            self.previous = None
            return
        stamp = data.get("sampledMs", data["at"] * 1000)
        if self.previous and stamp == self.previous[0]:
            return
        row = {"at": data["at"]}
        for section, keys in GAUGES.items():
            source = data.get(section) or {}
            for key in keys.split():
                if number(source.get(key)):
                    row[key] = source[key]
        for phase in (data["tick"].get("window") or {}).get("phases", []):
            key = PHASES.get(phase.get("name"))
            if key and number(phase.get("ms")):
                row[key] = phase["ms"]
        current = data.get("counters") or {}
        if self.previous:
            old_stamp, old = self.previous
            dt = (stamp - old_stamp) / 1000
            for key in COUNTERS:
                if dt <= 0 or not number(current.get(key)) or not number(old.get(key)) or current[key] < old[key]:
                    continue
                delta = current[key] - old[key]
                self.totals[key] = self.totals.get(key, 0) + delta
                self.durations[key] = self.durations.get(key, 0) + dt
                row[key + "PerSecond"] = round(delta / dt, 3)
        self.previous = stamp, current
        self.rows.append(row)

    def summary(self):
        if not self.rows:
            raise RuntimeError("No unpaused /api/live world samples")
        keys = sorted(set().union(*(row.keys() for row in self.rows)) - {"at"})
        averages = {k: round(statistics.mean(row[k] for row in self.rows if k in row), 4) for k in keys}
        for key in self.totals:
            averages[key + "PerSecond"] = round(self.totals[key] / self.durations[key], 4)
        return {"samples": len(self.rows), "start": self.rows[0]["at"], "end": self.rows[-1]["at"], "mean": averages,
                "max": {k: max(row[k] for row in self.rows if k in row) for k in keys}}


def read_summary(path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    result = data.get("workload", data).get("mean", {})
    if not result or not all(number(v) and v >= 0 for v in result.values()):
        raise ValueError("Expected a workload reference or a benchmark summary with numeric means")
    if not any(k in result for k in MATCH):
        raise ValueError("Reference has no comparable workload fields")
    return {k: v for k, v in result.items() if k in MATCH or k in CHURN}


def compare(mean, reference, tolerance):
    """Compare inputs rather than scoring the work we are trying to speed up."""
    values = {}
    missing = []
    unavailable = []
    deviations = []
    for key in MATCH:
        if key not in reference:
            unavailable.append(key)
            continue
        if key not in mean:
            missing.append(key)
            continue
        target = reference[key]
        actual = mean[key]
        error = (actual - target) / target if target else None
        if abs(actual - target) > tolerance * target:
            deviations.append(key)
        values[key] = dict(target=target, actual=actual, deltaPercent=round(100 * error, 2) if error is not None else None)
    churn = {key: dict(target=reference.get(key), actual=mean.get(key)) for key in CHURN}
    return dict(tolerance=tolerance, deviations=deviations, missing=missing, metrics=values, churn=churn,
                referenceUnavailable=unavailable, withinTolerance=bool(values) and not (unavailable or deviations or missing))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, default=8080)
    parser.add_argument("--seconds", type=int, default=120)
    args = parser.parse_args()
    password = os.environ.get("MEITOU_ADMIN_PASSWORD")
    if not password or args.seconds < 2 or not 1 <= args.port <= 65535:
        parser.error("Provide MEITOU_ADMIN_PASSWORD, a valid local admin port and at least two seconds")
    workload = Workload()
    # The first request on an idle dashboard arms the sampler and can return 204.
    deadline = time.monotonic() + args.seconds
    while True:
        workload.add(admin_request(args.port, password, "/api/live"))
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            break
        time.sleep(min(1, remaining))
    if len(workload.rows) < 2:
        raise RuntimeError("Insufficient unpaused samples")
    print(json.dumps(workload.summary(), allow_nan=False))


if __name__ == "__main__":
    try:
        main()
    except (OSError, RuntimeError, ValueError, http.client.HTTPException) as error:
        sys.exit(str(error))
