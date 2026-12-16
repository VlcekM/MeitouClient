namespace Meitou.Game.Rendering.Gpu;

/// <summary>
/// How making a guarded program's pipelines went in earlier runs on this device and driver (<see cref="PipelineFaultGuard"/>).
/// </summary>
public enum PipelineRecord
{
    /// <summary>
    /// None of its pipelines was made on this device and driver yet.
    /// </summary>
    Unknown,

    /// <summary>
    /// One was made without trouble.
    /// </summary>
    Made,

    /// <summary>
    /// The driver faulted making one: the run ended there.
    /// </summary>
    Faulted,
}

/// <summary>
/// A driver that faults making a pipeline (an access violation in its shader compiler) ends the game at once; .NET cannot catch it (#2142: the
/// physical sky's pipeline on an Intel HD 620, driver 101.2140). While a guarded program's pipeline is being made, a marker file names the program.
/// A start that finds the marker knows the previous run died there and records the program as faulted on that device and driver, so its renderer
/// does without it from then on. A program made without trouble is recorded as made, once per device and driver. Both files sit in the data folder
/// (<see cref="Data.World.LoadCaches.Root"/>; the game's device only); deleting <see cref="RecordFile"/> tries every program again. A guarded name
/// is a program's or, for a pipeline whose program is not guarded, the pipeline's own (#2596: <c>characters see-through</c> of the characters'
/// colour program).
/// </summary>
internal sealed class PipelineFaultGuard
{
    #region Records

    /// <summary>
    /// The records' file: a line per program and device, <c>device, driver, program, made or faulted</c> separated by tabs; a later line wins.
    /// </summary>
    public const string RecordFile = "pipeline-faults.txt";

    /// <summary>
    /// The marker's file: a line per guarded pipeline being made, <c>device, driver, program</c> separated by tabs. Pipelines are made on several
    /// threads at once, so it lists every one in flight: a fault in any of them is recorded, not only in the last one entered.
    /// </summary>
    const string MarkerFile = "pipeline-making.txt";

    /// <summary>
    /// The folder of both files; null when there is no place for them (nothing is guarded).
    /// </summary>
    readonly string? _folder;

    /// <summary>
    /// This device and driver as the files name them: <c>device</c> tab <c>driver</c>.
    /// </summary>
    readonly string _device;

    /// <summary>
    /// The records of this device and driver, by program name.
    /// </summary>
    readonly Dictionary<string, PipelineRecord> _records = [];

    /// <summary>
    /// The programs whose pipelines are guarded.
    /// </summary>
    readonly HashSet<string> _guarded = [];

    /// <summary>
    /// The guarded names whose pipelines are being made now, once per making (the marker's lines).
    /// </summary>
    readonly List<string> _making = [];

    /// <summary>
    /// Guards the records and the marker (pipelines are made on several threads).
    /// </summary>
    readonly object _gate = new();

    /// <summary>
    /// Reads the records of the device <paramref name="deviceName"/> with the driver <paramref name="driverVersion"/> from
    /// <paramref name="folder"/> (null: nothing is guarded), after recording the program the previous run died making.
    /// </summary>
    public PipelineFaultGuard(string? folder, string deviceName, string driverVersion)
    {
        _folder = folder;
        _device = $"{Clean(deviceName)}\t{Clean(driverVersion)}";
        if (folder is null) return;

        TakeMarker();
        ReadRecords();
    }

    /// <summary>
    /// Guards the pipelines of the program, or the pipeline, named <paramref name="program"/> from now on and returns how making them went before
    /// (made, when there is no folder to guard with).
    /// </summary>
    public PipelineRecord Guard(string program)
    {
        lock (_gate)
        {
            if (_folder is null) return PipelineRecord.Made;

            _guarded.Add(program);
            return _records.GetValueOrDefault(program);
        }
    }

    /// <summary>
    /// The scope of making the pipeline <paramref name="pipeline"/> of <paramref name="program"/>: the marker names the program, or the pipeline
    /// when only it is guarded, until the scope ends (nothing when neither is guarded).
    /// </summary>
    public Making Enter(string pipeline, string program)
    {
        lock (_gate)
        {
            if (_folder is null) return default;

            string? name = _guarded.Contains(program) ? program
                : _guarded.Contains(pipeline) ? pipeline
                : null;
            if (name is null) return default;

            _making.Add(name);
            WriteMarker();
            return new Making(this, name);
        }
    }

    /// <summary>
    /// The previous run's marker, each of its lines recorded as a fault of its device and driver and written to the log; then gone. Every pipeline
    /// in flight when the run ended counts: one made without trouble beside the faulting one costs its effect, a fault left unrecorded every start.
    /// </summary>
    void TakeMarker()
    {
        string? marker = TryRead(MarkerFile);
        if (marker is null) return;

        TryDelete(MarkerFile);
        foreach (string line in marker.Split('\n'))
            RecordFault(line.Trim());
    }

    /// <summary>
    /// One marker line recorded as faulted and written to the log (nothing for a line that is not one).
    /// </summary>
    void RecordFault(string line)
    {
        string[] fields = line.Split('\t');
        if (fields.Length != 3) return;

        TryAppend($"{line}\tfaulted");
        Console.WriteLine($"pipeline  the previous run ended in the driver making a pipeline of {fields[2]} on {fields[0]}, driver {fields[1]}: "
            + $"done without it on that device and driver from now on ({RecordFile} in the data folder)");
    }

    /// <summary>
    /// This device and driver's records from the records' file.
    /// </summary>
    void ReadRecords()
    {
        string? text = TryRead(RecordFile);
        if (text is null) return;

        string prefix = _device + "\t";
        foreach (string line in text.Split('\n'))
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;

            string[] fields = line.TrimEnd('\r').Split('\t');
            if (fields.Length != 4) continue;

            _records[fields[2]] = fields[3] == "faulted" ? PipelineRecord.Faulted : PipelineRecord.Made;
        }
    }

    /// <summary>
    /// Records <paramref name="program"/> as made on this device and driver, unless it already is.
    /// </summary>
    void RecordMade(string program)
    {
        lock (_gate)
        {
            if (_records.GetValueOrDefault(program) == PipelineRecord.Made) return;

            _records[program] = PipelineRecord.Made;
            TryAppend($"{_device}\t{Clean(program)}\tmade");
        }
    }

    /// <summary>
    /// Ends a making of <paramref name="name"/>: its line leaves the marker, which goes with the last one.
    /// </summary>
    void Leave(string name)
    {
        lock (_gate)
        {
            _making.Remove(name);
            WriteMarker();
        }
    }

    /// <summary>
    /// Writes the marker with a line per making in flight, or deletes it when there is none (under the gate).
    /// </summary>
    void WriteMarker()
    {
        if (_making.Count == 0)
        {
            TryDelete(MarkerFile);
            return;
        }

        var lines = _making.Select(name => $"{_device}\t{Clean(name)}");
        TryWrite(MarkerFile, string.Join('\n', lines));
    }

    /// <summary>
    /// A name without the files' separators.
    /// </summary>
    static string Clean(string name) => name.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    #endregion

    #region Making

    /// <summary>
    /// The making of one guarded pipeline (<see cref="Enter"/>), under its guarded name: <see cref="Made"/> once it is made, then disposed; the
    /// default one guards nothing.
    /// </summary>
    public readonly struct Making(PipelineFaultGuard? guard, string name) : IDisposable
    {
        /// <summary>
        /// The pipeline was made: its name is recorded as made.
        /// </summary>
        public void Made() => guard?.RecordMade(name);

        /// <summary>
        /// The making is over, made or not: its line leaves the marker.
        /// </summary>
        public void Dispose() => guard?.Leave(name);
    }

    #endregion

    #region Files

    /// <summary>
    /// The text of a file in the folder; null when it is missing or cannot be read.
    /// </summary>
    string? TryRead(string name)
    {
        try
        {
            string path = Path.Combine(_folder!, name);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a file in the folder; a folder that cannot be written guards nothing.
    /// </summary>
    void TryWrite(string name, string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(_folder!, name), text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Adds a line to the records' file.
    /// </summary>
    void TryAppend(string line)
    {
        try
        {
            File.AppendAllText(Path.Combine(_folder!, RecordFile), line + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Deletes a file in the folder, when it is there.
    /// </summary>
    void TryDelete(string name)
    {
        try
        {
            File.Delete(Path.Combine(_folder!, name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    #endregion
}
