using Meitou.Data.Save;

namespace Meitou.Tests.Save;

/// <summary>
/// How <see cref="SaveFolder"/> finds a file by name: as spelled on disk first, else with case ignored (#3872).
/// </summary>
public class SaveFolderTests
{
    /// <summary>
    /// A name spelled in other letter case still finds its file (a save copied from Windows); on a case-sensitive file system, two files whose names
    /// differ only by case (clans <c>Sand</c> and <c>sand</c>, saved before #3872) each keep their own file. Skipped where the file system cannot
    /// hold both.
    /// </summary>
    [Fact]
    public void A_name_finds_the_file_spelled_so_else_the_one_differing_by_case()
    {
        string root = Path.Combine(Path.GetTempPath(), "meitou-savefolder-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string platoons = Path.Combine(root, SaveFolder.PlatoonDirectory);
            Directory.CreateDirectory(platoons);
            File.WriteAllText(Path.Combine(platoons, "Sand_0.platoon"), "Sand");
            File.WriteAllText(Path.Combine(platoons, "sand_0.platoon"), "sand");
            var folder = SaveFolder.Open(root);

            Assert.True(folder.Exists("PLATOON/SAND_0.PLATOON"));

            bool caseSensitive = Directory.GetFiles(platoons).Length == 2;
            Assert.SkipUnless(caseSensitive, "The file system cannot hold names that differ only by case.");
            Assert.Equal("Sand", File.ReadAllText(folder.Resolve("platoon/Sand_0.platoon")!));
            Assert.Equal("sand", File.ReadAllText(folder.Resolve("platoon/sand_0.platoon")!));
            Assert.Equal(2, folder.PlatoonFiles.Count());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
