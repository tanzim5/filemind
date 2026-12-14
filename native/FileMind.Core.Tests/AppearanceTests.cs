using FileMind.Core;
using Xunit;

public class AppearanceTests
{
    [Fact]
    public void NewProfilesUseAmoledGlassAndSavedChoicesWin()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(folder.FullName);
            var settings = AppSettings.Load(paths);
            Assert.Equal("amoled", settings.Theme);
            Assert.True(settings.Glass);

            settings.Theme = "system";
            settings.Glass = false;
            settings.Save(paths);
            var restored = AppSettings.Load(paths);
            Assert.Equal("system", restored.Theme);
            Assert.False(restored.Glass);
        }
        finally { folder.Delete(true); }
    }
}
