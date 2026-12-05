using System;
using System.IO;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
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
    private const int StoragePermissionRequestCode = 4107;
    private CMain? _game;
    private AView? _view;
    private bool _gameStarted;
    private bool _permissionRequestInProgress;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (HasClientResourceAccess())
            StartClient();
        else
            RequestClientResourceAccess();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _permissionRequestInProgress = false;

        if (!_gameStarted && HasClientResourceAccess())
            StartClient();
    }

    public override void OnRequestPermissionsResult(
        int requestCode,
        string[] permissions,
        Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (requestCode != StoragePermissionRequestCode)
            return;

        _permissionRequestInProgress = false;
        if (HasClientResourceAccess())
            StartClient();
        else
            ShowStorageAccessPrompt();
    }

    private bool HasClientResourceAccess()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            return global::Android.OS.Environment.IsExternalStorageManager;

        return CheckSelfPermission(Manifest.Permission.ReadExternalStorage) == Permission.Granted &&
               CheckSelfPermission(Manifest.Permission.WriteExternalStorage) == Permission.Granted;
    }

    private void RequestClientResourceAccess()
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            ShowStorageAccessPrompt();

            if (_permissionRequestInProgress)
                return;

            _permissionRequestInProgress = true;
            var intent = new Intent(Settings.ActionManageAppAllFilesAccessPermission);
            intent.SetData(global::Android.Net.Uri.Parse("package:" + PackageName));

            try
            {
                StartActivity(intent);
            }
            catch (ActivityNotFoundException)
            {
                StartActivity(new Intent(Settings.ActionManageAllFilesAccessPermission));
            }

            return;
        }

        if (!_permissionRequestInProgress)
        {
            _permissionRequestInProgress = true;
            RequestPermissions(
                new[]
                {
                    Manifest.Permission.ReadExternalStorage,
                    Manifest.Permission.WriteExternalStorage,
                },
                StoragePermissionRequestCode);
        }
    }

    private void ShowStorageAccessPrompt()
    {
        var prompt = new TextView(this)
        {
            Text = "需要允许本应用访问设备上的所有文件，才能读取 /storage/emulated/0/mir2 游戏资源。\n\n点击此处打开权限设置，授权后返回应用。",
            Gravity = GravityFlags.Center,
            TextSize = 18,
        };
        prompt.SetTextColor(global::Android.Graphics.Color.White);
        prompt.SetBackgroundColor(global::Android.Graphics.Color.Black);
        prompt.Click += (_, _) => RequestClientResourceAccess();
        SetContentView(prompt);
    }

    private void StartClient()
    {
        if (_gameStarted)
            return;

        _gameStarted = true;

        try
        {
            var coordinator = new MobileBootstrapCoordinator();
            coordinator.EnsureInitializedAsync().GetAwaiter().GetResult();

            // The bootstrap coordinator and the game must use the same resource root.
            // Passing AppDataDirectory here silently bypassed the user's local mir2 folder.
            string clientRoot = coordinator.ClientRoot;
            Directory.CreateDirectory(clientRoot);

            _game = new CMain(clientRoot)
            {
                IsMouseVisible = false,
            };

            _view = _game.Services.GetService(typeof(AView)) as AView
                ?? throw new InvalidOperationException("MonoGame 未返回 Android 原生游戏视图。");

            SetContentView(_view);
            _game.Run();
        }
        catch
        {
            _gameStarted = false;
            throw;
        }
    }
}
