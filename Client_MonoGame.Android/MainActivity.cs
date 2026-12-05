using Android.App;
using Android.Content;
using Android.Content.PM;
using AUri = global::Android.Net.Uri;
using AEnvironment = global::Android.OS.Environment;
using ABuild = global::Android.OS.Build;
using ABuildVersionCodes = global::Android.OS.BuildVersionCodes;
using ASettings = global::Android.Provider.Settings;
using Android.OS;
using Android.Views;
using Microsoft.Xna.Framework;
using MonoShare;
using MonoShare.Maui.Services;
using AView = Android.Views.View;

namespace Client_MonoGame.Android;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.Landscape,
    ConfigurationChanges = ConfigChanges.ScreenSize |
                           ConfigChanges.Orientation |
                           ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize |
                           ConfigChanges.Density)]
public sealed class MainActivity : AndroidGameActivity
{
    private CMain? _game;
    private AView? _view;
    private bool _initializationStarted;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (HasLocalResourceAccess())
            InitializeGame();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (!_initializationStarted && HasLocalResourceAccess())
            InitializeGame();
    }

    private bool HasLocalResourceAccess()
    {
        if (ABuild.VERSION.SdkInt < ABuildVersionCodes.R || AEnvironment.IsExternalStorageManager)
            return true;

        try
        {
            var intent = new Intent(
                ASettings.ActionManageAppAllFilesAccessPermission,
                AUri.Parse("package:" + PackageName));
            StartActivity(intent);
        }
        catch
        {
            StartActivity(new Intent(ASettings.ActionManageAllFilesAccessPermission));
        }

        return false;
    }

    private void InitializeGame()
    {
        if (_initializationStarted)
            return;
        _initializationStarted = true;

        var coordinator = new MobileBootstrapCoordinator();
        coordinator.EnsureInitializedAsync().GetAwaiter().GetResult();

        _game = new CMain(coordinator.ClientRoot)
        {
            IsMouseVisible = false,
        };

        _view = _game.Services.GetService(typeof(AView)) as AView
            ?? throw new InvalidOperationException("MonoGame 未返回 Android 原生游戏视图。");

        SetContentView(_view);
        _game.Run();
    }
}
