using Meitou.Content;
using Meitou.Data.Save;

namespace Meitou.Tests.Save;

public class SaveCatalogTests
{
    [Theory]
    [InlineData("../escape")][InlineData("CON")][InlineData("slot.")][InlineData("a/b")]
    public void NamesCannotEscapeTheSaveRootOrUseReservedFileNames(string name) =>
        Assert.Throws<ArgumentException>(() => SaveCatalog.Folder(Path.GetTempPath(), name));

    [Fact]
    public void SlotsKeepTheirSourceAndReadHeaderDetailsWithoutReadingTheWorld()
    {
        string root = Path.Combine(Path.GetTempPath(), "meitou-catalog-" + Guid.NewGuid());
        try
        {
            string own = Path.Combine(root, "own"), original = Path.Combine(root, "original");
            void Slot(string parent, string name, int day)
            {
                var game = new SaveBuilder().Game;
                game.Camera.Day = day;
                game.Camera.PlayerMoney = 123;
                game.Camera.Members = 2;
                string folder = SaveCatalog.Folder(parent, name);
                Directory.CreateDirectory(folder);
                using var output = File.Create(Path.Combine(folder, SaveFolder.QuickSaveName));
                game.Quick.Write(output);
            }
            Slot(own, "same-name", 7);
            Slot(original, "same-name", 9);
            Directory.CreateDirectory(Path.Combine(own, "not-a-save"));
            var slots = SaveCatalog.Scan(own, original, own);

            Assert.Equal(2, slots.Count);
            Assert.Single(slots, s => s.Writable);
            Assert.Single(slots, s => !s.Writable);

            var info = SaveCatalog.ReadInfo(slots.Single(s => s.Writable));

            Assert.Equal(7, info.Day);
            Assert.Equal(123, info.Funds);
            Assert.Equal(2, info.Members);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SaveModListScanFindsNewerSavesInSubdirectoriesAndSkipsTempFolders()
    {
        string root = Path.Combine(Path.GetTempPath(), "meitou-modlist-" + Guid.NewGuid());
        try
        {
            void WriteQuickSave(string folder, DateTime writeUtc)
            {
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, SaveFolder.QuickSaveName);
                File.WriteAllBytes(file, []);
                File.SetLastWriteTimeUtc(file, writeUtc);
            }

            string meitouRoot = Path.Combine(root, "meitou");
            string kenshiRoot = Path.Combine(root, "kenshi");
            var t0 = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
            WriteQuickSave(Path.Combine(meitouRoot, "top-save"), t0);
            WriteQuickSave(Path.Combine(meitouRoot, "playthrough", "nested-save"), t0.AddMinutes(5));
            WriteQuickSave(Path.Combine(meitouRoot, "d1", "d2", "d3", "d4", "at-limit"), t0.AddMinutes(3));
            WriteQuickSave(Path.Combine(meitouRoot, "_current0", "temp-save"), t0.AddMinutes(10));
            WriteQuickSave(Path.Combine(meitouRoot, "backup.old", "old-save"), t0.AddMinutes(10));
            WriteQuickSave(Path.Combine(meitouRoot, ".hidden", "dot-save"), t0.AddMinutes(10));
            WriteQuickSave(Path.Combine(meitouRoot, "d1", "d2", "d3", "d4", "d5", "too-deep"), t0.AddMinutes(10));
            WriteQuickSave(Path.Combine(kenshiRoot, "kenshi-top"), t0.AddMinutes(1));
            WriteQuickSave(Path.Combine(kenshiRoot, "sub", "kenshi-nested"), t0.AddMinutes(10));

            var slots = SaveModList.Scan([(meitouRoot, "Meitou"), (kenshiRoot, "Kenshi")]);

            Assert.Equal(["nested-save", "at-limit", "kenshi-top", "top-save"], slots.Select(s => s.Name).ToArray());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
