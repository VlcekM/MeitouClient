using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Editor;

/// <summary>
/// Bounded Undo/Redo history (<c>Ctrl+Z</c>, <c>Ctrl+Y</c>, <c>Ctrl+Shift+Z</c>) for the level editor's Terrain Features, Transform window
/// (level buildings, non-level sites, layout pieces) and Terrain Fog edits. Cleared whenever the world is replaced.
/// </summary>
sealed class LevelEditorHistory(PlayerInterface player, LevelEditorPanel panel)
{
    #region Entries & State

    /// <summary>
    /// Maximum number of undo steps retained per session.
    /// </summary>
    const int MaxEntries = 64;

    /// <summary>
    /// Millisecond window within which consecutive fog slider updates merge into a single undo step.
    /// </summary>
    const long FogMergeMs = 400;

    /// <summary>
    /// Base type for one reversible level editor action.
    /// </summary>
    abstract class Entry;

    /// <summary>
    /// A newly placed terrain feature.
    /// </summary>
    sealed class FeaturePlacedEntry(string key, MapFeature feature) : Entry
    {
        /// <summary>
        /// Current key of the placed feature (updated on redo when re-placed).
        /// </summary>
        public string Key = key;

        /// <summary>
        /// Exact feature placement recorded at creation.
        /// </summary>
        public MapFeature Feature = feature;
    }

    /// <summary>
    /// A deleted terrain feature.
    /// </summary>
    sealed class FeatureDeletedEntry(string key, MapFeature feature) : Entry
    {
        /// <summary>
        /// Current key of the feature (updated when restored on undo).
        /// </summary>
        public string Key = key;

        /// <summary>
        /// Exact feature placement captured before deletion.
        /// </summary>
        public MapFeature Feature = feature;
    }

    /// <summary>
    /// A moved, rotated or scaled terrain feature.
    /// </summary>
    sealed class FeatureChangedEntry(string key, MapFeature before, MapFeature after) : Entry
    {
        /// <summary>
        /// Current key of the feature.
        /// </summary>
        public string Key = key;

        /// <summary>
        /// Feature state before and after the edit.
        /// </summary>
        public MapFeature Before = before, After = after;
    }

    /// <summary>
    /// A Ctrl-dragged terrain feature that left a copy at its original pose and moved the dragged feature to a new pose.
    /// </summary>
    sealed class FeatureDuplicatedEntry(string originalKey, string copyKey, MapFeature before, MapFeature after) : Entry
    {
        /// <summary>
        /// Keys of the dragged feature and the copy left behind.
        /// </summary>
        public string OriginalKey = originalKey, CopyKey = copyKey;

        /// <summary>
        /// Original pose (also the copy's pose) and moved pose.
        /// </summary>
        public MapFeature Before = before, After = after;
    }

    /// <summary>
    /// A level building or layout piece moved, rotated, reset or reverted in the Transform window.
    /// </summary>
    sealed class ObjectMovedEntry(string key, Vector3 beforePos, Quaternion beforeRot, Vector3 afterPos, Quaternion afterRot) : Entry
    {
        /// <summary>
        /// Current key of the object (remapped when a cross-zone move assigns a new key).
        /// </summary>
        public string Key = key;

        /// <summary>
        /// World positions and rotations before and after the edit.
        /// </summary>
        public Vector3 BeforePos = beforePos, AfterPos = afterPos;

        /// <summary>
        /// Rotations before and after the edit.
        /// </summary>
        public Quaternion BeforeRot = beforeRot, AfterRot = afterRot;
    }

    /// <summary>
    /// A non-level site (player, town-owned or ruined) moved, rotated or reset in the Transform window.
    /// </summary>
    sealed class SiteMovedEntry(string siteId, Vector3 beforePos, Quaternion beforeRot, int floor, string? parent, bool outside,
        Vector3 afterPos, Quaternion afterRot) : Entry
    {
        /// <summary>
        /// Site instance id and parent id (if any).
        /// </summary>
        public string SiteId = siteId;

        /// <summary>
        /// Parent building id (null when outdoor).
        /// </summary>
        public string? Parent = parent;

        /// <summary>
        /// Stored floor number and outside flag.
        /// </summary>
        public int Floor = floor;

        /// <summary>
        /// Stored outside flag.
        /// </summary>
        public bool Outside = outside;

        /// <summary>
        /// Positions before and after the move.
        /// </summary>
        public Vector3 BeforePos = beforePos, AfterPos = afterPos;

        /// <summary>
        /// Rotations before and after the move.
        /// </summary>
        public Quaternion BeforeRot = beforeRot, AfterRot = afterRot;
    }

    /// <summary>
    /// A fog volume list edit (add, remove, property change, or handle drag).
    /// </summary>
    sealed class FogChangedEntry(IReadOnlyList<FogFeature> before, IReadOnlyList<FogFeature> after, long timestampMs) : Entry
    {
        /// <summary>
        /// Full fog volume lists before and after the edit.
        /// </summary>
        public IReadOnlyList<FogFeature> Before = before, After = after;

        /// <summary>
        /// Monotonic millisecond timestamp for coalescing rapid slider drags.
        /// </summary>
        public long TimestampMs = timestampMs;
    }

    /// <summary>
    /// Undo and redo stacks (oldest at index 0, newest at the end).
    /// </summary>
    readonly List<Entry> _undo = [], _redo = [];

    /// <summary>
    /// Drops all history (called when the world is replaced).
    /// </summary>
    internal void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    #endregion

    #region Recording

    /// <summary>
    /// Records a newly placed terrain feature.
    /// </summary>
    internal void RecordFeaturePlaced(string key, MapFeature feature) => Push(new FeaturePlacedEntry(key, feature));

    /// <summary>
    /// Records a deleted terrain feature.
    /// </summary>
    internal void RecordFeatureDeleted(string key, MapFeature feature) => Push(new FeatureDeletedEntry(key, feature));

    /// <summary>
    /// Records a terrain feature move, rotation or scale edit.
    /// </summary>
    internal void RecordFeatureChanged(string key, MapFeature before, MapFeature after) => Push(new FeatureChangedEntry(key, before, after));

    /// <summary>
    /// Records a Ctrl-drag copy+move of a terrain feature as one atomic undo step.
    /// </summary>
    internal void RecordFeatureDuplicated(string originalKey, string copyKey, MapFeature before, MapFeature after) =>
        Push(new FeatureDuplicatedEntry(originalKey, copyKey, before, after));

    /// <summary>
    /// Records a level building or layout piece move/rotation/revert in the Transform window.
    /// </summary>
    internal void RecordObjectMoved(string key, Vector3 beforePos, Quaternion beforeRot, Vector3 afterPos, Quaternion afterRot) =>
        Push(new ObjectMovedEntry(key, beforePos, beforeRot, afterPos, afterRot));

    /// <summary>
    /// Records a non-level site move/rotation in the Transform window.
    /// </summary>
    internal void RecordSiteMoved(string siteId, Vector3 beforePos, Quaternion beforeRot, int floor, string? parent, bool outside,
        Vector3 afterPos, Quaternion afterRot) =>
        Push(new SiteMovedEntry(siteId, beforePos, beforeRot, floor, parent, outside, afterPos, afterRot));

    /// <summary>
    /// Records a fog volume edit, coalescing rapid slider changes within <see cref="FogMergeMs"/> into one step.
    /// </summary>
    internal void RecordFogChanged(IReadOnlyList<FogFeature> before, IReadOnlyList<FogFeature> after, bool merge = false)
    {
        long now = Environment.TickCount64;
        if (merge && _undo.Count > 0 && _undo[^1] is FogChangedEntry prev && now - prev.TimestampMs <= FogMergeMs)
        {
            prev.After = after;
            prev.TimestampMs = now;
            _redo.Clear();
            return;
        }

        Push(new FogChangedEntry(before, after, now));
    }

    /// <summary>
    /// Appends <paramref name="entry"/> to the undo stack, clears redo, and trims past <see cref="MaxEntries"/>.
    /// </summary>
    void Push(Entry entry)
    {
        _undo.Add(entry);
        if (_undo.Count > MaxEntries) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>
    /// Updates every history entry naming <paramref name="oldKey"/> to <paramref name="newKey"/> (after a cross-zone move or feature restore).
    /// </summary>
    internal void RemapKey(string oldKey, string newKey)
    {
        if (string.Equals(oldKey, newKey, StringComparison.Ordinal)) return;

        foreach (var entry in _undo.Concat(_redo))
        {
            switch (entry)
            {
                case FeaturePlacedEntry e when e.Key == oldKey: e.Key = newKey; break;
                case FeatureDeletedEntry e when e.Key == oldKey: e.Key = newKey; break;
                case FeatureChangedEntry e when e.Key == oldKey: e.Key = newKey; break;
                case FeatureDuplicatedEntry e:
                    if (e.OriginalKey == oldKey) e.OriginalKey = newKey;
                    if (e.CopyKey == oldKey) e.CopyKey = newKey;
                    break;
                case ObjectMovedEntry e when e.Key == oldKey: e.Key = newKey; break;
            }
        }
    }

    #endregion

    #region Undo & Redo

    /// <summary>
    /// Undoes the most recent recorded level editor action; returns true when an entry was applied.
    /// </summary>
    internal bool Undo()
    {
        if (_undo.Count == 0) return false;

        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Apply(entry, undo: true);
        _redo.Add(entry);
        player.InterfaceSounds.Sound("Building_Undo");
        return true;
    }

    /// <summary>
    /// Redoes the most recently undone level editor action; returns true when an entry was applied.
    /// </summary>
    internal bool Redo()
    {
        if (_redo.Count == 0) return false;

        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Apply(entry, undo: false);
        _undo.Add(entry);
        player.InterfaceSounds.Sound("General_Click");
        return true;
    }

    /// <summary>
    /// Applies <paramref name="entry"/> in the requested direction (<paramref name="undo"/> true: reverse; false: replay).
    /// </summary>
    void Apply(Entry entry, bool undo)
    {
        switch (entry)
        {
            case FeaturePlacedEntry placed:
                ApplyFeatureExistence(ref placed.Key, placed.Feature, restore: !undo);
                break;
            case FeatureDeletedEntry deleted:
                ApplyFeatureExistence(ref deleted.Key, deleted.Feature, restore: undo);
                break;
            case FeatureChangedEntry changed:
                ApplyFeatureChange(changed.Key, undo ? changed.Before : changed.After);
                break;
            case FeatureDuplicatedEntry dup:
                ApplyFeatureDuplicate(dup, undo);
                break;
            case ObjectMovedEntry moved:
                ApplyObjectMove(moved, undo);
                break;
            case SiteMovedEntry site:
                ApplySiteMove(site, undo);
                break;
            case FogChangedEntry fog:
                ApplyFogChange(undo ? fog.Before : fog.After);
                break;
        }
    }

    /// <summary>
    /// Restores or deletes a terrain feature and updates the Transform window and history keys.
    /// </summary>
    void ApplyFeatureExistence(ref string key, MapFeature feature, bool restore)
    {
        if (restore)
        {
            if (panel.Services?.RestoreFeature?.Invoke(feature) is not { } restored) return;

            string previous = key;
            key = restored;
            RemapKey(previous, restored);
            panel.Transform.Show(restored);
            return;
        }

        if (panel.Services?.DeleteFeature?.Invoke(key) == true && panel.Transform.Shows(key))
            panel.Transform.Close();
    }

    /// <summary>
    /// Moves, rotates and scales a terrain feature to <paramref name="target"/> and refreshes the Transform window.
    /// </summary>
    void ApplyFeatureChange(string key, MapFeature target)
    {
        if (panel.Services?.MoveFeature?.Invoke(key, target.Position, target.Rotation, target.Scale) is null) return;
        if (panel.Transform.Shows(key)) panel.Transform.Refresh();
    }

    /// <summary>
    /// Reverses or replays a Ctrl-drag feature duplication + move.
    /// </summary>
    void ApplyFeatureDuplicate(FeatureDuplicatedEntry dup, bool undo)
    {
        if (undo)
        {
            panel.Services?.DeleteFeature?.Invoke(dup.CopyKey);
            ApplyFeatureChange(dup.OriginalKey, dup.Before);
            return;
        }

        if (panel.Services?.RestoreFeature?.Invoke(dup.Before) is { } restoredCopy)
        {
            string previous = dup.CopyKey;
            dup.CopyKey = restoredCopy;
            RemapKey(previous, restoredCopy);
        }

        ApplyFeatureChange(dup.OriginalKey, dup.After);
    }

    /// <summary>
    /// Reverses or replays a Transform window move of a level building or layout piece.
    /// </summary>
    void ApplyObjectMove(ObjectMovedEntry moved, bool undo)
    {
        if (panel.Services?.Move is not { } move) return;

        var pos = undo ? moved.BeforePos : moved.AfterPos;
        var rot = undo ? moved.BeforeRot : moved.AfterRot;
        string oldKey = moved.Key;
        if (move(oldKey, pos, rot) is not { } nextKey) return;

        if (nextKey != oldKey)
        {
            moved.Key = nextKey;
            RemapKey(oldKey, nextKey);
            if (panel.Transform.Shows(oldKey)) panel.Transform.Show(nextKey);
            return;
        }

        if (panel.Transform.Shows(oldKey)) panel.Transform.Refresh();
    }

    /// <summary>
    /// Reverses or replays a Transform window move of a non-level site.
    /// </summary>
    void ApplySiteMove(SiteMovedEntry site, bool undo)
    {
        var pos = undo ? site.BeforePos : site.AfterPos;
        var rot = undo ? site.BeforeRot : site.AfterRot;
        player.Say(player.Build.Gizmo.MakeMoveCommand(site.SiteId, pos, rot, site.Floor, site.Parent, site.Outside));
        panel.Transform.ApplySiteHistory(site.SiteId, pos, rot);
    }

    /// <summary>
    /// Restores a recorded fog volume list and keeps the Transform window aligned.
    /// </summary>
    void ApplyFogChange(IReadOnlyList<FogFeature> volumes)
    {
        if (panel.Services?.Fog is not { } fog) return;

        fog.ReplaceAll(volumes);
        if (panel.Transform.ShowsFog) panel.Transform.Refresh();
    }

    #endregion
}
