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

    [Fact]
    public void IconMotionIsOnUntilItIsTurnedOff()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(folder.FullName);
            Assert.True(AppSettings.Load(paths).IconMotion);

            var settings = AppSettings.Load(paths);
            settings.IconMotion = false;
            settings.Save(paths);
            Assert.False(AppSettings.Load(paths).IconMotion);
        }
        finally { folder.Delete(true); }
    }
}
