// ImageCrystal modifications by xenon, 2026-10-18; see NOTICE.ImageCrystal.txt.
/*
ImageGlass Project - Image viewer for Windows
Copyright (C) 2010 - 2026 DUONG DIEU PHAP
Project homepage: https://imageglass.org

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using D2Phap;
using ImageGlass.Base;
using ImageGlass.Base.Diagnostics;
using ImageGlass.Base.InstanceManagement;
using ImageGlass.Base.WinApi;
using ImageGlass.Settings;
using System.Diagnostics;
using System.Globalization;

namespace ImageGlass;

internal static class Program
{
    private static ExplorerView? _foregroundShell;
    private static string _foregroundShellPath = "";
    private static string _inputImagePathFromArgs = "";

    public static string APP_SINGLE_INSTANCE_ID => "{e4d72b9f-1531-49d4-a87a-49d9c5cc2f60}";

    /// <summary>
    /// Gets the path of the image file from the arguments.
    /// </summary>
    public static string InputImagePathFromArgs => _inputImagePathFromArgs;

    /// <summary>
    /// Gets the Shell object of foreground window
    /// </summary>
    public static ExplorerView? ForegroundShell
    {
        get => _foregroundShell;
        set
        {
            _foregroundShell = value;

            try
            {
                _foregroundShellPath = _foregroundShell?.GetTabViewPath() ?? "";
            }
            catch
            {
                _foregroundShellPath = "";
                _foregroundShell = null;
            }
        }
    }

    /// <summary>
    /// Gets the arguments passed to the application.
    /// </summary>
    public static string[] Args { get; set; } = [];



    /// <summary>
    /// The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        MemoryProbe.Capture("startup.entry");
        Program.Args = Environment.GetCommandLineArgs();


        #region App configs

        // use independent culture for formatting or parsing a string
        CultureInfo.DefaultThreadCurrentCulture =
            CultureInfo.DefaultThreadCurrentUICulture =
            Thread.CurrentThread.CurrentCulture =
            Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;

        // Issue #360: IG periodically searching for dismounted device.
        WindowApi.SetAppErrorMode();
        ApplicationConfiguration.Initialize();


        // App-level exception handler for non-debugger
        if (!Debugger.IsAttached)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

            AppDomain.CurrentDomain.UnhandledException += (object sender, UnhandledExceptionEventArgs e) => Config.HandleException((Exception)e.ExceptionObject);

            Application.ThreadException += (object sender, ThreadExceptionEventArgs e) => Config.HandleException(e.Exception);
        }

        #endregion


        try
        {
            // load application configs
            Config.Load();
            MemoryProbe.Capture("startup.config-loaded");
        }
        catch (Exception ex)
        {
            Config.Language = [];

            Config.ShowError(null, title: Config.Language["_._Error"],
                heading: "Could not load user settings",
                description: $"The user configuration file:\r\n{App.ConfigDir(PathType.File, Source.UserFilename)}\r\n\r\nappears to be corrupted or contains an invalid value. Please review the details below to address the issue before proceeding.",
                details: ex.ToString(), buttons: PopupButton.Close);

            return;
        }


        // get foreground shell
        if (Config.ShouldUseExplorerSortOrder)
        {
            var shell = new EggShell();
            ForegroundShell = shell.GetForegroundWindowView();
        }

        // save init input path
        UpdateInputImagePath();


        // check and run Quick setup
        if (CheckAndRunQuickSetup()) return;


        // checks and runs app instance(s)
        RunAppInstances();

        // dispose foreground shell
        ForegroundShell = null;
        MemoryProbe.Capture("shutdown");
    }


    /// <summary>
    /// Checks if the Quick setup dialog should be opened.
    /// </summary>
    /// <returns>
    /// <list type="bullet">
    ///   <item><c>true</c> if the Quick setup is required.</item>
    ///   <item><c>false</c> if the Quick setup is not required.</item>
    /// </list>
    /// </returns>
    public static bool CheckAndRunQuickSetup()
    {
        var requiredQuickSetup = false;

        if (Config.QuickSetupVersion < Const.QUICK_SETUP_VERSION)
        {
            FrmMain.IG_OpenQuickSetupDialog();

            requiredQuickSetup = true;
            Application.Exit();
        }

        return requiredQuickSetup;
    }









    /// <summary>
    /// Checks and runs app instance(s)
    /// </summary>
    private static void RunAppInstances()
    {
        if (Config.EnableMultiInstances)
        {
            Local.FrmMain?.Dispose();
            Application.Run(Local.FrmMain = new FrmMain());
        }
        else
        {
            // single instance is required
            using var instance = new SingleInstance(APP_SINGLE_INSTANCE_ID);

            if (instance.IsFirstInstance)
            {
                instance.ArgsReceived += Instance_ArgumentsReceived;
                instance.ListenForArgsFromChildInstances();

                Local.FrmMain?.Dispose();
                Application.Run(Local.FrmMain = new FrmMain());
            }
            else
            {
                _ = instance.PassArgsToFirstInstanceAsync(Environment.GetCommandLineArgs());
            }
        }
    }


    /// <summary>
    /// Check if we can use the foreground shell folder for loading images
    /// </summary>
    public static bool CanUseForegroundShell()
    {
        // check if we should load images from foreground window
        var inputImageDirPath = Path.GetDirectoryName(InputImagePathFromArgs) ?? "";
        var isFromSearchWindow = _foregroundShellPath.StartsWith(EggShell.SEARCH_MS_PROTOCOL, StringComparison.OrdinalIgnoreCase);
        var isFromSavedSearch = _foregroundShellPath.EndsWith(".search-ms", StringComparison.OrdinalIgnoreCase);
        var isFromSameDir = inputImageDirPath.Equals(_foregroundShellPath, StringComparison.OrdinalIgnoreCase);

        var useForegroundWindow = ForegroundShell != null
            && !string.IsNullOrEmpty(InputImagePathFromArgs)
            && (isFromSearchWindow || isFromSavedSearch || isFromSameDir);

        return useForegroundWindow;
    }


    /// <summary>
    /// Update input path from arguments
    /// </summary>
    public static void UpdateInputImagePath(string? path = null)
    {
        var pathToLoad = path ?? string.Empty;

        if (string.IsNullOrWhiteSpace(pathToLoad) && Program.Args.Length >= 2)
        {
            // get path from params
            var cmdPath = Program.Args
                .Skip(1)
                .FirstOrDefault(i => !i.StartsWith(Const.CONFIG_CMD_PREFIX, StringComparison.Ordinal));

            if (!string.IsNullOrEmpty(cmdPath))
            {
                pathToLoad = cmdPath;
            }
        }

        _inputImagePathFromArgs = pathToLoad;
    }



    private static void Instance_ArgumentsReceived(object? sender, ArgsReceivedEventArgs e)
    {
        if (Local.FrmMain == null) return;


        // Attempt to run a 2nd instance of IG when multi-instance turned off.
        // The primary instance will crash if no file provided
        // (e.g. by double-clicking on .EXE in explorer).
        var argsCount = e.Arguments.Count(i => i != null);

        var args = new string[argsCount];
        Array.Copy(e.Arguments, args, argsCount);

        // Execute our delegate on the forms thread!
        Local.FrmMain.Invoke(ActivateWindow, (object)args);
    }


    /// <summary>
    /// Pass arguments and activate the main window
    /// </summary>
    private static void ActivateWindow(string[] args)
    {
        if (Local.FrmMain == null) return;
        Program.Args = args;


        // get foreground shell
        if (Config.ShouldUseExplorerSortOrder)
        {
            var shell = new EggShell();
            ForegroundShell = shell.GetForegroundWindowView();
        }

        // save init input path
        UpdateInputImagePath();

        // load image file from arg in a new tab (or focus existing tab)
        Local.FrmMain.OpenFilesFromExternalInstance(args);

        // Issues #774, #855: if IG is normal or maximized, do nothing. If IG is minimized,
        // restore it to previous state.
        if (Local.FrmMain.WindowState == FormWindowState.Minimized)
        {
            WindowApi.ShowAppWindow(Local.FrmMain.Handle, SHOW_WINDOW_CMD.SW_RESTORE);
        }
        else
        {
            // Hack for issue #620: IG does not activate in normal / maximized window state
            Local.FrmMain.TopMost = true;
            WindowApi.ClickOnWindow(Local.FrmMain.Handle, Local.FrmMain.PointToScreen(new(0, 0)));
            Local.FrmMain.TopMost = Config.EnableWindowTopMost;
        }
    }



}
