using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using AUri = global::Android.Net.Uri;
using AEnvironment = global::Android.OS.Environment;
using ABuild = global::Android.OS.Build;
using ABuildVersionCodes = global::Android.OS.BuildVersionCodes;
using ASettings = global::Android.Provider.Settings;
using Android.OS;
using Android.Views;
using Android.Widget;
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
    private TextView? _startupStatus;
    private bool _initializationStarted;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        ShowStartupStatus("正在检查本地游戏资源…");
        if (HasLocalResourceAccess())
            _ = InitializeGameAsync();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (!_initializationStarted && HasLocalResourceAccess())
        {
            ShowStartupStatus("正在初始化游戏…");
            _ = InitializeGameAsync();
        }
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

        ShowStartupStatus("需要授予“所有文件访问权限”，授权后返回应用。");
        return false;
    }

    private void ShowStartupStatus(string message)
    {
        RunOnUiThread(() =>
        {
            try
            {
                if (_startupStatus == null)
                {
                    _startupStatus = new TextView(this)
                    {
                        Gravity = GravityFlags.Center,
                        TextSize = 18,
                    };
                    _startupStatus.SetTextColor(Android.Graphics.Color.White);
                    _startupStatus.SetBackgroundColor(Android.Graphics.Color.Black);
                }
                _startupStatus.Text = message;
                SetContentView(_startupStatus);
            }
            catch
            {
            }
        });
    }

    private async Task InitializeGameAsync()
    {
        if (_initializationStarted)
            return;
        _initializationStarted = true;

        try
        {
            ShowStartupStatus("正在初始化本地资源目录…");
            var coordinator = new MobileBootstrapCoordinator();

            // Do not synchronously wait on bootstrap initialization on Android's UI
            // thread. A stalled filesystem/package operation previously left only
            // the black MAUI splash surface visible and gave no failure information.
            await coordinator.EnsureInitializedAsync();

            ShowStartupStatus("本地资源目录已就绪，正在启动客户端…");
            _game = new CMain(coordinator.ClientRoot)
            {
                IsMouseVisible = false,
            };

            _view = _game.Services.GetService(typeof(AView)) as AView
                ?? throw new InvalidOperationException("MonoGame 未返回 Android 原生游戏视图。");

            SetContentView(_view);
            _startupStatus = null;
            _game.Run();
        }
        catch (Exception ex)
        {
            CMain.SaveError("Android 启动失败：" + ex);
            ShowStartupStatus("客户端启动失败：\n" + ex.Message + "\n\n详细错误已写入 MobileErrors.log。");
        }
    }
}
