using System.Diagnostics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Local echo of research queue, crafting queue, furnace, and character perma-job actions on a replica (docs/replication.md "Responsiveness").
/// Each domain keeps absolute overrides computed against the currently shown snapshot so rapid clicks, cancels, and reorders never double-apply
/// when server snapshots catch up. Machine overrides (crafting and furnaces) settle against the fast-tracked newest tick; research and character
/// job overrides settle against the interpolated shown tick.
/// </summary>
sealed class ProductionEcho
{
    #region Pending

    /// <summary>
    /// Predicted research snapshot override.
    /// </summary>
    sealed record ResearchOverride(ResearchSnapshot Research, uint Ping, long SentAt);

    /// <summary>
    /// Predicted crafting queue, repeat toggle, and smith prediction entries for one bench site.
    /// </summary>
    sealed record CraftOverride(CraftView Craft, CraftSmithView? Smith, uint Ping, long SentAt);

    /// <summary>
    /// Predicted furnace active state for one furnace site.
    /// </summary>
    sealed record FurnaceOverride(bool Burning, uint Ping, long SentAt);

    /// <summary>
    /// Predicted perma-job list (and optional Jobs switch enable) for one character.
    /// </summary>
    sealed record JobsOverride(IReadOnlyList<PermaJob> Jobs, bool EnableJobsSwitch, uint Ping, long SentAt);

    /// <summary>
    /// Pending research queue/tree override, if any.
    /// </summary>
    ResearchOverride? _research;

    /// <summary>
    /// Pending crafting bench overrides by site id.
    /// </summary>
    readonly Dictionary<string, CraftOverride> _crafts = new(StringComparer.Ordinal);

    /// <summary>
    /// Pending furnace active overrides by site id.
    /// </summary>
    readonly Dictionary<string, FurnaceOverride> _furnaces = new(StringComparer.Ordinal);

    /// <summary>
    /// Pending character perma-job overrides by character id.
    /// </summary>
    readonly Dictionary<CharacterId, JobsOverride> _jobs = [];

    /// <summary>
    /// Whether any research, crafting, furnace, or job override is active.
    /// </summary>
    public bool Active => _research is not null || _crafts.Count > 0 || _furnaces.Count > 0 || _jobs.Count > 0;

    /// <summary>
    /// Whether <paramref name="command"/> is a research, crafting, furnace, or job command this echo predicts locally.
    /// </summary>
    public static bool Echoes(SimCommand command) => command is QueueResearch
        or CancelResearch
        or MoveResearch
        or QueueCraft
        or CancelCraft
        or MoveCraft
        or RepeatCrafts
        or IncinerateFurnace
        or AddJob
        or AddOrderJob
        or RemoveJob
        or MoveJob
        or SetJobHaulReach;

    /// <summary>
    /// Applies <paramref name="command"/> against <paramref name="shown"/> and records the resulting absolute override.
    /// </summary>
    public bool Add(SimCommand command, uint ping, WorldSnapshot shown)
    {
        long now = Stopwatch.GetTimestamp();
        return command switch
        {
            QueueResearch queue => ApplyQueueResearch(queue, ping, now, shown),
            CancelResearch cancel => ApplyCancelResearch(cancel, ping, now, shown),
            MoveResearch move => ApplyMoveResearch(move, ping, now, shown),
            QueueCraft craft => ApplyQueueCraft(craft, ping, now, shown),
            CancelCraft cancel => ApplyCancelCraft(cancel, ping, now, shown),
            MoveCraft move => ApplyMoveCraft(move, ping, now, shown),
            RepeatCrafts repeat => ApplyRepeatCrafts(repeat, ping, now, shown),
            IncinerateFurnace burn => ApplyIncinerateFurnace(burn, ping, now, shown),
            AddJob add => ApplyAddJob(add, ping, now, shown),
            AddOrderJob add => ApplyAddOrderJob(add, ping, now, shown),
            RemoveJob remove => ApplyRemoveJob(remove, ping, now, shown),
            MoveJob move => ApplyMoveJob(move, ping, now, shown),
            SetJobHaulReach reach => ApplySetJobHaulReach(reach, ping, now, shown),
            _ => false,
        };
    }

    /// <summary>
    /// Drops settled overrides against <paramref name="serverTick"/> (the fast-tracked newest tick).
    /// </summary>
    public bool Settle(long serverTick, ReplicaPings pings, double timeoutSeconds)
    {
        bool changed = false;
        if (_research is { } res && SeatEcho.Applied(res.Ping, res.SentAt, serverTick, pings, timeoutSeconds))
        {
            _research = null;
            changed = true;
        }

        changed |= EchoMap.Settle(_crafts, o => SeatEcho.Applied(o.Ping, o.SentAt, serverTick, pings, timeoutSeconds));
        changed |= EchoMap.Settle(_furnaces, o => SeatEcho.Applied(o.Ping, o.SentAt, serverTick, pings, timeoutSeconds));
        changed |= EchoMap.Settle(_jobs, o => SeatEcho.Applied(o.Ping, o.SentAt, serverTick, pings, timeoutSeconds));
        return changed;
    }

    /// <summary>
    /// Clears all pending production overrides (new world or resync).
    /// </summary>
    public void Clear()
    {
        _research = null;
        _crafts.Clear();
        _furnaces.Clear();
        _jobs.Clear();
    }

    #endregion

    #region Showing

    /// <summary>
    /// Patches <paramref name="snapshot"/> with any active research, crafting, furnace, and job overrides, preserving live server progress on the
    /// active front craft or research item while the override is alive.
    /// </summary>
    public WorldSnapshot Apply(WorldSnapshot snapshot)
    {
        if (!Active) return snapshot;

        var research = PatchResearch(snapshot.Research);
        var (machines, smiths) = PatchMachinesAndSmiths(snapshot);
        var characters = PatchJobs(snapshot);

        if (ReferenceEquals(research, snapshot.Research) && machines is null && smiths is null && characters is null)
            return snapshot;

        return snapshot with
        {
            Research = research,
            Machines = machines ?? snapshot.Machines,
            Smiths = smiths ?? snapshot.Smiths,
            Characters = characters ?? snapshot.Characters,
        };
    }

    /// <summary>
    /// Applies the pending research override while carrying over live server rate and front-item progress.
    /// </summary>
    ResearchSnapshot PatchResearch(ResearchSnapshot server)
    {
        if (_research is not { } over) return server;

        var predicted = over.Research;
        var queue = predicted.Queue;
        if (queue.Count > 0 && server.Queue.Count > 0 && queue[0].Id == server.Queue[0].Id && queue[0].Progress != server.Queue[0].Progress)
        {
            var live = new List<(string Id, string Name, float Progress, float Hours)>(queue);
            live[0] = (live[0].Id, live[0].Name, server.Queue[0].Progress, live[0].Hours);
            queue = live;
        }

        return predicted with { Rate = server.Rate, Queue = queue };
    }

    /// <summary>
    /// Applies pending crafting queue/repeat/smith overrides and furnace active toggles onto machines.
    /// </summary>
    (MachineSnapshot[]? Machines, Dictionary<string, CraftSmithView>? Smiths) PatchMachinesAndSmiths(WorldSnapshot snapshot)
    {
        if (_crafts.Count == 0 && _furnaces.Count == 0) return (null, null);

        MachineSnapshot[]? machines = null;
        Dictionary<string, CraftSmithView>? smiths = null;
        for (int i = 0; i < snapshot.Machines.Count; i++)
        {
            var m = snapshot.Machines[i];
            var updated = m;

            if (_crafts.TryGetValue(m.Site, out var craftOver) && m.Craft is { } serverCraft)
            {
                var nextCraft = MergeCraftProgress(craftOver.Craft, serverCraft, m.Site, snapshot);
                updated = updated with { Craft = nextCraft };

                if (craftOver.Smith is { } smith)
                {
                    smiths ??= new Dictionary<string, CraftSmithView>(snapshot.Smiths, StringComparer.Ordinal);
                    smiths[m.Site] = smith;
                }
            }

            if (_furnaces.TryGetValue(m.Site, out var furnaceOver) && updated.Furnace is { } f && f.Burning != furnaceOver.Burning)
            {
                var output = updated.Output is { } o ? o with { Fill = 0 } : updated.Output;
                updated = updated with
                {
                    Furnace = f with { Burning = furnaceOver.Burning },
                    Output = output,
                    Status = (byte)(furnaceOver.Burning ? 2 : 0),
                };
            }

            if (ReferenceEquals(updated, m)) continue;

            machines ??= [.. snapshot.Machines];
            machines[i] = updated;
        }

        return (machines, smiths);
    }

    /// <summary>
    /// Keeps live progress and quantities with each bill while a queue edit is in flight. Legacy jobs have no identity, so only match
    /// the running recipe when both views show a legacy job.
    /// </summary>
    static CraftView MergeCraftProgress(CraftView predicted, CraftView server, string site, WorldSnapshot snapshot)
    {
        List<(string Key, string Name, float Progress, float Hours)>? queue = null;
        List<CraftBill?>? bills = null;

        for (int i = 0; i < predicted.Queue.Count; i++)
        {
            if (predicted.BillAt(i) is not { } bill) continue;

            int live = server.BillIndex(bill.Id);
            if ((uint)live >= (uint)server.Queue.Count || predicted.Queue[i].Key != server.Queue[live].Key) continue;

            if (bill != server.BillAt(live))
            {
                bills ??= [.. predicted.Bills];
                bills[i] = server.BillAt(live);
            }

            if (predicted.Queue[i].Progress == server.Queue[live].Progress) continue;

            queue ??= [.. predicted.Queue];
            queue[i] = server.Queue[live];
        }

        var merged = predicted with
        {
            Queue = queue ?? predicted.Queue,
            Bills = bills ?? predicted.Bills,
            Done = server.Done,
            BaseStock = server.BaseStock,
            GradedStock = server.GradedStock,
        };

        return WithRunningCraft(merged, server, site, snapshot);
    }

    /// <summary>
    /// Applies pending character perma-job overrides (and turns on <see cref="CharacterOrders.Jobs"/> when a job was added).
    /// </summary>
    CharacterSnapshot[]? PatchJobs(WorldSnapshot snapshot)
    {
        if (_jobs.Count == 0) return null;

        CharacterSnapshot[]? chars = null;
        for (int i = 0; i < snapshot.Characters.Count; i++)
        {
            var c = snapshot.Characters[i];
            if (!_jobs.TryGetValue(c.Id, out var over)) continue;

            var nextOrders = over.EnableJobsSwitch ? c.Orders | CharacterOrders.Jobs : c.Orders;
            if (ReferenceEquals(c.Jobs, over.Jobs) && nextOrders == c.Orders) continue;

            chars ??= [.. snapshot.Characters];
            var copy = c.Copy();
            copy.Jobs = over.Jobs;
            copy.Orders = nextOrders;
            chars[i] = copy;
        }

        return chars;
    }

    #endregion

    #region Research

    /// <summary>
    /// Echoes <see cref="QueueResearch"/>: verifies availability, appends to the queue, removes from available, marks the tree node queued, and
    /// unlocks queued prerequisites on dependent nodes so chained clicks work immediately.
    /// </summary>
    bool ApplyQueueResearch(QueueResearch cmd, uint ping, long now, WorldSnapshot shown)
    {
        var r = shown.Research;
        if (r.Queue.Any(q => q.Id == cmd.Research)) return false;

        int availIdx = -1;
        for (int i = 0; i < r.Available.Count; i++)
            if (r.Available[i].Id == cmd.Research) { availIdx = i; break; }

        int treeIdx = -1;
        for (int i = 0; i < r.Tree.Count; i++)
            if (r.Tree[i].Id == cmd.Research) { treeIdx = i; break; }

        if (availIdx >= 0)
        {
            var opt = r.Available[availIdx];
            if (opt.BenchTooLow || !opt.Affordable || opt.RequirementsUnmet) return false;
        }
        else if (treeIdx >= 0)
        {
            var node = r.Tree[treeIdx];
            if (node.State != ResearchTreeNodeState.Available || node.BenchTooLow || !node.Affordable || node.RequirementsUnmet) return false;
        }
        else
        {
            return false;
        }

        string name = availIdx >= 0 ? r.Available[availIdx].Name : r.Tree[treeIdx].Name;
        float progress = availIdx >= 0 ? r.Available[availIdx].Progress : r.Tree[treeIdx].Progress;
        float hours = availIdx >= 0 ? r.Available[availIdx].Hours : r.Tree[treeIdx].Hours;

        var queue = new List<(string Id, string Name, float Progress, float Hours)>(r.Queue.Count + 1);
        queue.AddRange(r.Queue);
        queue.Add((cmd.Research, name, progress, hours));

        var queuedIds = queue.Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
        var queuedNames = queue.Select(q => q.Name).ToHashSet(StringComparer.Ordinal);

        var tree = RebuildTreeAfterQueueChange(r.Tree, queuedIds, queuedNames, newlyPaid: cmd.Research, progressMap: null);
        var available = RebuildAvailableAfterQueue(r.Available, availIdx, queuedNames, tree);

        _research = new ResearchOverride(r with { Queue = queue, Available = available, Tree = tree }, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="CancelResearch"/>: removes the research from the queue, prunes dependent queued entries (<c>PruneUnmetQueue</c>), and
    /// restores them to <see cref="ResearchSnapshot.Available"/> and <see cref="ResearchSnapshot.Tree"/>.
    /// </summary>
    bool ApplyCancelResearch(CancelResearch cmd, uint ping, long now, WorldSnapshot shown)
    {
        var r = shown.Research;
        int at = -1;
        for (int i = 0; i < r.Queue.Count; i++)
            if (r.Queue[i].Id == cmd.Research) { at = i; break; }
        if (at < 0) return false;

        var queue = new List<(string Id, string Name, float Progress, float Hours)>(r.Queue);
        var removedProgress = new Dictionary<string, float>(StringComparer.Ordinal) { [queue[at].Id] = queue[at].Progress };
        queue.RemoveAt(at);

        var nodesById = r.Tree.ToDictionary(n => n.Id, StringComparer.Ordinal);
        bool pruned;
        do
        {
            pruned = false;
            var queuedNow = queue.Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < queue.Count; i++)
            {
                if (!nodesById.TryGetValue(queue[i].Id, out var node)) continue;

                bool unmet = false;
                for (int p = 0; p < node.PrerequisiteIds.Count; p++)
                {
                    string pre = node.PrerequisiteIds[p];
                    if (queuedNow.Contains(pre)) continue;
                    if (nodesById.TryGetValue(pre, out var preNode) && preNode.TimesDone > 0) continue;

                    unmet = true;
                    break;
                }

                if (!unmet) continue;

                removedProgress[queue[i].Id] = queue[i].Progress;
                queue.RemoveAt(i);
                pruned = true;
                break;
            }
        }
        while (pruned);

        var queuedIds = queue.Select(q => q.Id).ToHashSet(StringComparer.Ordinal);
        var queuedNames = queue.Select(q => q.Name).ToHashSet(StringComparer.Ordinal);
        var tree = RebuildTreeAfterQueueChange(r.Tree, queuedIds, queuedNames, newlyPaid: null, progressMap: removedProgress);
        var available = RebuildAvailableAfterCancel(r.Available, removedProgress, queuedNames, tree);

        _research = new ResearchOverride(r with { Queue = queue, Available = available, Tree = tree }, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="MoveResearch"/> using <see cref="Simulation.Session.WorldRules.ResearchOrderFix"/> to validate the drop.
    /// </summary>
    bool ApplyMoveResearch(MoveResearch move, uint ping, long now, WorldSnapshot shown)
    {
        var r = shown.Research;
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < r.Queue.Count; i++) positions[r.Queue[i].Id] = i;

        if (!positions.TryGetValue(move.Research, out int from) || !positions.TryGetValue(move.Target, out int to) || from == to)
            return false;

        if (!CanMoveResearch(r, positions, from, to, shown.Rules.ResearchOrderFix)) return false;

        var queue = new List<(string Id, string Name, float Progress, float Hours)>(r.Queue);
        var item = queue[from];
        queue.RemoveAt(from);
        queue.Insert(to, item);

        _research = new ResearchOverride(r with { Queue = queue }, ping, now);
        return true;
    }

    /// <summary>
    /// Mirrors <c>ProductionSystem.CanMoveResearch</c> using the tech tree's prerequisite edges.
    /// </summary>
    static bool CanMoveResearch(ResearchSnapshot r, Dictionary<string, int> positions, int from, int to, bool fixOrder)
    {
        var nodesById = r.Tree.ToDictionary(n => n.Id, StringComparer.Ordinal);
        for (int i = 0; i < r.Queue.Count; i++)
        {
            if (!nodesById.TryGetValue(r.Queue[i].Id, out var node)) continue;

            for (int p = 0; p < node.PrerequisiteIds.Count; p++)
            {
                string pre = node.PrerequisiteIds[p];
                if (nodesById.TryGetValue(pre, out var preNode) && preNode.TimesDone > 0) continue;

                if (!positions.TryGetValue(pre, out int index))
                {
                    if (!fixOrder) return false;
                    continue;
                }

                if (fixOrder)
                {
                    if (index < i && IndexAfterMove(index, from, to) >= IndexAfterMove(i, from, to)) return false;
                }
                else
                {
                    int swapped = index == from ? to : index == to ? from : index;
                    if (swapped >= i) return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Index of <paramref name="index"/> after moving <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    static int IndexAfterMove(int index, int from, int to)
    {
        if (index == from) return to;
        if (from < to && index > from && index <= to) return index - 1;
        if (from > to && index >= to && index < from) return index + 1;

        return index;
    }

    /// <summary>
    /// Updates <see cref="ResearchSnapshot.Tree"/> nodes to reflect queued ids, paid status, and requirement flags.
    /// </summary>
    static IReadOnlyList<ResearchTreeNode> RebuildTreeAfterQueueChange(IReadOnlyList<ResearchTreeNode> tree, HashSet<string> queuedIds,
        HashSet<string> queuedNames, string? newlyPaid, Dictionary<string, float>? progressMap)
    {
        if (tree.Count == 0) return tree;

        var doneIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tree.Count; i++)
            if (tree[i].TimesDone > 0) doneIds.Add(tree[i].Id);

        var result = new ResearchTreeNode[tree.Count];
        for (int i = 0; i < tree.Count; i++)
        {
            var node = tree[i];
            if (node.State == ResearchTreeNodeState.Completed)
            {
                result[i] = node;
                continue;
            }

            bool isQueued = queuedIds.Contains(node.Id);
            bool paid = node.Paid || isQueued || string.Equals(node.Id, newlyPaid, StringComparison.Ordinal)
                || (progressMap is not null && progressMap.ContainsKey(node.Id));
            bool affordable = paid || node.Affordable;
            float progress = progressMap is not null && progressMap.TryGetValue(node.Id, out float saved) ? saved : node.Progress;

            bool reqUnmet = false;
            for (int p = 0; p < node.PrerequisiteIds.Count; p++)
            {
                string pre = node.PrerequisiteIds[p];
                if (!doneIds.Contains(pre) && !queuedIds.Contains(pre))
                {
                    reqUnmet = true;
                    break;
                }
            }

            var reqs = UpdateRequirements(node.Requirements, queuedNames);
            var nextState = isQueued ? ResearchTreeNodeState.Queued
                : node.State == ResearchTreeNodeState.Locked ? ResearchTreeNodeState.Locked
                : !node.BenchTooLow && affordable && !reqUnmet ? ResearchTreeNodeState.Available
                : ResearchTreeNodeState.Blocked;

            result[i] = node with
            {
                State = nextState,
                Paid = paid,
                Affordable = affordable,
                Cost = paid ? [] : node.Cost,
                Progress = progress,
                Requirements = reqs,
                RequirementsUnmet = reqUnmet,
            };
        }

        return result;
    }

    /// <summary>
    /// Updates <see cref="ResearchSnapshot.Available"/> after queuing item <paramref name="queuedIndex"/>.
    /// </summary>
    static IReadOnlyList<ResearchOption> RebuildAvailableAfterQueue(IReadOnlyList<ResearchOption> available, int queuedIndex,
        HashSet<string> queuedNames, IReadOnlyList<ResearchTreeNode> tree)
    {
        var treeById = tree.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var next = new List<ResearchOption>(available.Count);
        for (int i = 0; i < available.Count; i++)
        {
            if (i == queuedIndex) continue;

            var opt = available[i];
            var reqs = UpdateRequirements(opt.Requirements, queuedNames);
            bool unmet = treeById.TryGetValue(opt.Id, out var node) ? node.RequirementsUnmet : reqs.Any(r => !r.Finished && !r.Queued);
            next.Add(opt with { Requirements = reqs, RequirementsUnmet = unmet });
        }

        return next;
    }

    /// <summary>
    /// Updates <see cref="ResearchSnapshot.Available"/> after cancelling/pruning entries in <paramref name="removedProgress"/>.
    /// </summary>
    static IReadOnlyList<ResearchOption> RebuildAvailableAfterCancel(IReadOnlyList<ResearchOption> available,
        Dictionary<string, float> removedProgress, HashSet<string> queuedNames, IReadOnlyList<ResearchTreeNode> tree)
    {
        var treeById = tree.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        var next = new List<ResearchOption>(available.Count + removedProgress.Count);

        for (int i = 0; i < available.Count; i++)
        {
            var opt = available[i];
            existingIds.Add(opt.Id);
            var reqs = UpdateRequirements(opt.Requirements, queuedNames);
            bool unmet = treeById.TryGetValue(opt.Id, out var node) ? node.RequirementsUnmet : reqs.Any(r => !r.Finished && !r.Queued);
            next.Add(opt with { Requirements = reqs, RequirementsUnmet = unmet });
        }

        foreach (var (id, prog) in removedProgress)
        {
            if (existingIds.Contains(id) || !treeById.TryGetValue(id, out var node)) continue;

            next.Add(new ResearchOption(node.Id, node.Name, node.Category, node.Level, node.Hours, Affordable: true, node.BenchTooLow, prog)
            {
                Description = node.Description,
                Cost = [],
                Paid = true,
                Requirements = node.Requirements,
                RequirementsUnmet = node.RequirementsUnmet,
                Unlocks = node.Unlocks,
            });
        }

        return next;
    }

    /// <summary>
    /// Refreshes the <c>Queued</c> flag of each requirement tuple against <paramref name="queuedNames"/>.
    /// </summary>
    static IReadOnlyList<(string Name, bool Finished, bool Queued)> UpdateRequirements(
        IReadOnlyList<(string Name, bool Finished, bool Queued)> requirements, HashSet<string> queuedNames)
    {
        if (requirements.Count == 0) return requirements;

        var updated = new (string Name, bool Finished, bool Queued)[requirements.Count];
        bool changed = false;
        for (int i = 0; i < requirements.Count; i++)
        {
            var (name, finished, queued) = requirements[i];
            bool nowQueued = queuedNames.Contains(name);
            updated[i] = (name, finished, nowQueued);
            if (nowQueued != queued) changed = true;
        }

        return changed ? updated : requirements;
    }

    #endregion

    #region Crafting & Furnace

    /// <summary>
    /// One queue row and its corresponding bill and smith prediction. All three move together.
    /// </summary>
    readonly record struct CraftRow((string Key, string Name, float Progress, float Hours) Job, CraftBill? Bill, CraftPrediction Prediction);

    /// <summary>
    /// A job the smith has yet to predict.
    /// </summary>
    static readonly CraftPrediction UnknownPrediction = new(-1, null, false, -1, -1);

    /// <summary>
    /// Echoes one persistent bill for its whole quantity, or the requested number of legacy jobs up to the queue limit.
    /// </summary>
    bool ApplyQueueCraft(QueueCraft order, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == order.Site);
        if (machine?.Craft is not { } craft) return false;
        if (!shown.Crafts.TryGetValue(order.Site, out var options)) return false;

        int add = order.RowsToAdd(craft.Queue.Count);
        if (add <= 0) return false;

        var option = options.FirstOrDefault(o => o.Key == order.Option);
        if (option is null || !option.Unlocked) return false;

        var bill = order.NewBill();
        if (bill is not null)
        {
            if (craft.BillIndex(bill.Id) >= 0) return false;

            if (option.Product is { } item)
            {
                int stock = CraftBillSettings.CountStock(craft.BaseStock, craft.GradedStock, option.Kind, item.Record, option.Level, bill.Settings);
                bill = bill.WithStock(stock);
            }
            craft = craft with { Repeat = false };
        }

        var smith = shown.Smiths.GetValueOrDefault(order.Site);
        var rows = CraftRows(craft, smith);
        for (int i = 0; i < add; i++)
        {
            rows.Add(new CraftRow((option.Key, option.Name, 0f, option.Hours), bill, UnknownPrediction));
        }

        return KeepCraftRows(order.Site, craft, smith, rows, ping, now);
    }

    /// <summary>
    /// Cancels a bill by identity even after a reorder. An index-only cancellation checks the queue revision.
    /// </summary>
    bool ApplyCancelCraft(CancelCraft order, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == order.Site);
        if (machine?.Craft is not { } craft) return false;

        int index = order.ResolveIndex(craft.QueueRevision, craft.BillIndex);
        if ((uint)index >= (uint)craft.Queue.Count) return false;

        var smith = shown.Smiths.GetValueOrDefault(order.Site);
        var rows = CraftRows(craft, smith);
        rows.RemoveAt(index);

        return KeepCraftRows(order.Site, craft, smith, rows, ping, now);
    }

    /// <summary>
    /// Moves a bill or a group of legacy jobs with the same revision, recipe and destination checks as the bench.
    /// </summary>
    bool ApplyMoveCraft(MoveCraft order, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == order.Site);
        if (machine?.Craft is not { } craft) return false;
        if (order.InsertionIndex(craft.QueueRevision, [.. craft.Queue.Select(q => q.Key)]) is not { } insert) return false;

        var smith = shown.Smiths.GetValueOrDefault(order.Site);
        var rows = CraftRows(craft, smith);
        order.MoveRows(rows, insert);

        return KeepCraftRows(order.Site, craft, smith, rows, ping, now);
    }

    /// <summary>
    /// Pairs each visible craft with its bill and smith prediction, allowing for the smith's slower refresh.
    /// </summary>
    static List<CraftRow> CraftRows(CraftView craft, CraftSmithView? smith)
    {
        var rows = new List<CraftRow>(craft.Queue.Count);
        for (int i = 0; i < craft.Queue.Count; i++)
        {
            var prediction = smith is not null && i < smith.Entries.Count ? smith.Entries[i] : UnknownPrediction;
            rows.Add(new CraftRow(craft.Queue[i], craft.BillAt(i), prediction));
        }

        return rows;
    }

    /// <summary>
    /// Stores a structural edit with the revision the server will give it so an immediate drag can use that revision.
    /// </summary>
    bool KeepCraftRows(string site, CraftView craft, CraftSmithView? smith, List<CraftRow> rows, uint ping, long now)
    {
        var next = craft with
        {
            Queue = [.. rows.Select(row => row.Job)],
            Bills = [.. rows.Select(row => row.Bill)],
            QueueRevision = craft.QueueRevision + 1,
        };
        if (smith is not null) smith = smith with { Entries = [.. rows.Select(row => row.Prediction)] };

        _crafts[site] = new CraftOverride(next, smith, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="RepeatCrafts"/> on top of any pending craft queue override for <see cref="RepeatCrafts.Site"/>.
    /// </summary>
    bool ApplyRepeatCrafts(RepeatCrafts repeat, uint ping, long now, WorldSnapshot shown)
    {
        var machine = shown.Machines.FirstOrDefault(m => m.Site == repeat.Site);
        if (machine?.Craft is not { } craft || craft.Repeat == repeat.Repeat) return false;

        var smith = shown.Smiths.GetValueOrDefault(repeat.Site);
        _crafts[repeat.Site] = new CraftOverride(craft with { Repeat = repeat.Repeat }, smith, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="IncinerateFurnace"/> for a player-owned furnace.
    /// </summary>
    bool ApplyIncinerateFurnace(IncinerateFurnace burn, uint ping, long now, WorldSnapshot shown)
    {
        if (!SeatEcho.OwnsSite(shown, burn.Site)) return false;

        var machine = shown.Machines.FirstOrDefault(m => m.Site == burn.Site);
        if (machine?.Furnace is not { } f) return false;
        if (!f.Burning && machine.StorageEmpty) return false;

        _furnaces[burn.Site] = new FurnaceOverride(!f.Burning, ping, now);
        return true;
    }

    /// <summary>
    /// Shows the first runnable job after merging live bill quantities, keeping the server's item name and footprint for the same recipe.
    /// </summary>
    static CraftView WithRunningCraft(CraftView craft, CraftView server, string site, WorldSnapshot shown)
    {
        int active = craft.ActiveIndex();
        if (active < 0) return craft with { FrontName = null, FrontWidth = 1, FrontHeight = 1 };

        var front = craft.Queue[active];
        int running = server.ActiveIndex();
        if (running >= 0 && server.Queue[running].Key == front.Key)
        {
            var queue = craft.Queue;
            if (craft.BillAt(active) is null && server.BillAt(running) is null && front.Progress != server.Queue[running].Progress)
            {
                var live = queue.ToArray();
                live[active] = server.Queue[running];
                queue = live;
            }

            return craft with { Queue = queue, FrontName = server.FrontName, FrontWidth = server.FrontWidth, FrontHeight = server.FrontHeight };
        }

        var product = shown.Crafts.GetValueOrDefault(site)?.FirstOrDefault(o => o.Key == front.Key)?.Product;
        return craft with
        {
            FrontName = product?.Name ?? front.Name,
            FrontWidth = product?.Width ?? 1,
            FrontHeight = product?.Height ?? 1,
        };
    }

    #endregion

    #region Perma-Jobs

    /// <summary>
    /// Echoes <see cref="AddJob"/> onto each target character's job list using <see cref="PermaJobs.AddTo"/>.
    /// </summary>
    bool ApplyAddJob(AddJob add, uint ping, long now, WorldSnapshot shown)
    {
        var targets = TargetCharacters(add.Characters, shown);
        if (targets.Count == 0) return false;

        bool any = false;
        for (int i = 0; i < targets.Count; i++)
        {
            var c = targets[i];
            if (c.Animal && PermaJobs.JobOf(add.Type) is not (TaskType.AttackEnemies or TaskType.Bodyguard or TaskType.StayCloseToTarget))
                continue;

            var jobs = new List<PermaJob>(c.Jobs);
            if (!PermaJobs.AddTo(jobs, add.Type, new PermaJob(add.Type, add.Site), c.Animal)) continue;

            _jobs[c.Id] = new JobsOverride(jobs, EnableJobsSwitch: true, ping, now);
            any = true;
        }

        return any;
    }

    /// <summary>
    /// Echoes <see cref="AddOrderJob"/> onto each target character's job list (resolving robot first aid and targeted follow/bodyguard jobs).
    /// </summary>
    bool ApplyAddOrderJob(AddOrderJob add, uint ping, long now, WorldSnapshot shown)
    {
        var targets = TargetCharacters(add.Characters, shown);
        if (targets.Count == 0) return false;

        var ordered = add.Ordered;
        if (ordered == TaskType.FirstAidOrder && IsRobot(shown, add.Target))
            ordered = TaskType.FirstAidRobot;

        bool onCharacter = ordered is TaskType.Bodyguard or TaskType.StayCloseToTarget;
        bool targetExists = !onCharacter || InventoryGridHelper.CharacterOf(shown, add.Target) is not null;
        if (!targetExists) return false;

        bool any = false;
        for (int i = 0; i < targets.Count; i++)
        {
            var c = targets[i];
            if (onCharacter && c.Id == add.Target) continue;
            if (c.Animal && PermaJobs.JobOf(ordered) is not (TaskType.AttackEnemies or TaskType.Bodyguard or TaskType.StayCloseToTarget))
                continue;

            var job = onCharacter ? PermaJob.OfCharacter(ordered, add.Target) : PermaJob.Untargeted(ordered);
            var jobs = new List<PermaJob>(c.Jobs);
            if (!PermaJobs.AddTo(jobs, ordered, job, c.Animal)) continue;

            _jobs[c.Id] = new JobsOverride(jobs, EnableJobsSwitch: true, ping, now);
            any = true;
        }

        return any;
    }

    /// <summary>
    /// Echoes <see cref="RemoveJob"/> by removing the job at <see cref="RemoveJob.Index"/> immediately.
    /// </summary>
    bool ApplyRemoveJob(RemoveJob remove, uint ping, long now, WorldSnapshot shown)
    {
        if (InventoryGridHelper.CharacterOf(shown, remove.Character) is not { } c || !IsOwn(c, shown)) return false;
        if ((uint)remove.Index >= (uint)c.Jobs.Count) return false;

        var jobs = new List<PermaJob>(c.Jobs);
        jobs.RemoveAt(remove.Index);
        bool keepSwitch = _jobs.TryGetValue(c.Id, out var prev) && prev.EnableJobsSwitch;
        _jobs[c.Id] = new JobsOverride(jobs, keepSwitch, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="MoveJob"/> by reordering the job from <see cref="MoveJob.From"/> to <see cref="MoveJob.To"/> immediately.
    /// </summary>
    bool ApplyMoveJob(MoveJob move, uint ping, long now, WorldSnapshot shown)
    {
        if (InventoryGridHelper.CharacterOf(shown, move.Character) is not { } c || !IsOwn(c, shown)) return false;

        int count = c.Jobs.Count;
        if (move.From == move.To || (uint)move.From >= (uint)count || (uint)move.To >= (uint)count) return false;

        var jobs = new List<PermaJob>(c.Jobs);
        var job = jobs[move.From];
        jobs.RemoveAt(move.From);
        jobs.Insert(move.To, job);
        bool keepSwitch = _jobs.TryGetValue(c.Id, out var prev) && prev.EnableJobsSwitch;
        _jobs[c.Id] = new JobsOverride(jobs, keepSwitch, ping, now);
        return true;
    }

    /// <summary>
    /// Echoes <see cref="SetJobHaulReach"/> on top of any pending job list override for <see cref="SetJobHaulReach.Character"/>.
    /// </summary>
    bool ApplySetJobHaulReach(SetJobHaulReach set, uint ping, long now, WorldSnapshot shown)
    {
        if (set.Reach is { } reach && !Enum.IsDefined(reach)) return false;
        if (InventoryGridHelper.CharacterOf(shown, set.Character) is not { } c || !IsOwn(c, shown)) return false;
        if ((uint)set.Index >= (uint)c.Jobs.Count) return false;

        var job = c.Jobs[set.Index];
        if (!PermaJobs.HasHaulReach(job.Type) || job.HaulReach == set.Reach) return false;

        var jobs = new List<PermaJob>(c.Jobs);
        jobs[set.Index] = job with { HaulReach = set.Reach };
        bool keepSwitch = _jobs.TryGetValue(c.Id, out var prev) && prev.EnableJobsSwitch;
        _jobs[c.Id] = new JobsOverride(jobs, keepSwitch, ping, now);
        return true;
    }

    /// <summary>
    /// Own characters targeted by <paramref name="ids"/> (or the current selection when empty).
    /// </summary>
    static List<CharacterSnapshot> TargetCharacters(IReadOnlyList<CharacterId> ids, WorldSnapshot shown)
    {
        var result = new List<CharacterSnapshot>();
        if (ids.Count == 0)
        {
            for (int i = 0; i < shown.Characters.Count; i++)
                if (shown.Characters[i].Selected && IsOwn(shown.Characters[i], shown)) result.Add(shown.Characters[i]);
            return result;
        }

        for (int i = 0; i < ids.Count; i++)
            if (InventoryGridHelper.CharacterOf(shown, ids[i]) is { } c && IsOwn(c, shown)) result.Add(c);
        return result;
    }

    /// <summary>
    /// Whether <paramref name="c"/> belongs to the viewer's faction (or is controllable under admin NPC control).
    /// </summary>
    static bool IsOwn(CharacterSnapshot c, WorldSnapshot shown) =>
        c.IsPlayer ? c.Faction == shown.Viewer.Faction : shown.Viewer.ControlNpcs;

    /// <summary>
    /// Whether character <paramref name="id"/> has a robotic race.
    /// </summary>
    static bool IsRobot(WorldSnapshot shown, CharacterId id) =>
        InventoryGridHelper.CharacterOf(shown, id)?.Appearance?.Race?.GetBool("is robot") == true;

    #endregion
}
