using FileMind.Core;
using Xunit;

public class AppearanceTests
{
    [Fact]
    public void VoicePauseDefaultsAndRoundTrips()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(folder.FullName);
            var settings = AppSettings.Load(paths);
            Assert.Equal(1500, settings.VoicePauseMs);
            settings.VoicePauseMs = 3000;
            settings.Save(paths);
            Assert.Equal(3000, AppSettings.Load(paths).VoicePauseMs);
            settings.VoicePauseMs = -1;
            Assert.Equal(1500, settings.VoicePauseMs);
        }
        finally { folder.Delete(true); }
    }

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

    [Fact]
    public void TheWelcomeTourIsForNewPeopleAndStaysDueUntilItIsFinished()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(folder.FullName);
            var fresh = AppSettings.Load(paths);
            Assert.False(fresh.PointerGuides);
            Assert.True(fresh.WelcomeDue(hasLibrary: false));
            fresh.Save(paths);

            // Closed half way: by now the engine has made its library, and the tour is still wanted.
            var next = AppSettings.Load(paths);
            Assert.True(next.WelcomeDue(hasLibrary: true));
            next.Welcome = "done";
            next.Save(paths);
            Assert.False(AppSettings.Load(paths).WelcomeDue(hasLibrary: false));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void SomeoneWhoAlreadyUsesFileMindIsNotWelcomedAgain()
    {
        Assert.False(new AppSettings().WelcomeDue(hasLibrary: true));
        Assert.False(new AppSettings { RecentQueries = ["cat"] }.WelcomeDue(hasLibrary: false));
    }
}
