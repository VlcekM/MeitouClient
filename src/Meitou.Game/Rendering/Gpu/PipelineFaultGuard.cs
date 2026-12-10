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
/// (<see cref="Data.World.LoadCaches.Root"/>; the game's device only); deleting <see cref="RecordFile"/> tries every program again.
/// </summary>
internal sealed class PipelineFaultGuard
{
    #region Records

    /// <summary>
    /// The records' file: a line per program and device, <c>device, driver, program, made or faulted</c> separated by tabs; a later line wins.
    /// </summary>
    public const string RecordFile = "pipeline-faults.txt";

    /// <summary>
    /// The marker's file: <c>device, driver, program</c> of the pipeline being made, separated by tabs.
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
    /// Guards the pipelines of the program named <paramref name="program"/> from now on and returns how making them went before (made, when
    /// there is no folder to guard with).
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
    /// The scope of making one pipeline of <paramref name="program"/>: the marker names it until the scope ends (nothing for a program not guarded).
    /// </summary>
    public Making Enter(string program)
    {
        lock (_gate)
        {
            if (_folder is null || !_guarded.Contains(program)) return default;

            TryWrite(MarkerFile, $"{_device}\t{Clean(program)}");
            return new Making(this, program);
        }
    }

    /// <summary>
    /// The previous run's marker, recorded as a fault of its device and driver and written to the log; then gone.
    /// </summary>
    void TakeMarker()
    {
        string? marker = TryRead(MarkerFile)?.Trim();
        if (marker is null) return;

        TryDelete(MarkerFile);
        string[] fields = marker.Split('\t');
        if (fields.Length != 3) return;

        TryAppend($"{marker}\tfaulted");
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
    /// Ends a pipeline's making: the marker goes.
    /// </summary>
    void Leave()
    {
        lock (_gate) TryDelete(MarkerFile);
    }

    /// <summary>
    /// A name without the files' separators.
    /// </summary>
    static string Clean(string name) => name.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    #endregion

    #region Making

    /// <summary>
    /// The making of one guarded pipeline (<see cref="Enter"/>): <see cref="Made"/> once it is made, then disposed; the default one guards nothing.
    /// </summary>
    public readonly struct Making(PipelineFaultGuard? guard, string program) : IDisposable
    {
        /// <summary>
        /// The pipeline was made: the program is recorded as made.
        /// </summary>
        public void Made() => guard?.RecordMade(program);

        /// <summary>
        /// The making is over, made or not: the marker goes.
        /// </summary>
        public void Dispose() => guard?.Leave();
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
