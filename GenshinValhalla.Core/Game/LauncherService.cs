/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using GenshinValhalla.Helpers;

namespace GenshinValhalla.Services
{
    public enum LauncherDllLoadError
    {
        None,
        FileNotFound,
        LoadFailed,
        Exception
    }

    internal sealed class LauncherService
    {
        private const string DllName = "Launcher.dll";

        public static bool IsLauncherDllLoaded
        {
            get;
            private set;
        } = false;

        public static LauncherDllLoadError DllLoadError
        {
            get;
            private set;
        } = LauncherDllLoadError.None;


        static LauncherService()
        {
            try
            {
                string extractDirectory = AppContext.BaseDirectory;

                string absoluteDllPath = Path.Combine(extractDirectory, DllName);

                if (!File.Exists(absoluteDllPath))
                {
                    DebugLog.Info("LauncherService", $"Core file not found: {absoluteDllPath}");
                    IsLauncherDllLoaded = false;
                    DllLoadError = LauncherDllLoadError.FileNotFound;
                    return;
                }

                bool loaded = NativeLibrary.TryLoad(absoluteDllPath, out _);
                if (!loaded)
                {
                    DebugLog.Info("LauncherService",
                        $"Failed to load {DllName}. File exists but dependencies are missing or architecture mismatched.");
                    IsLauncherDllLoaded = false;
                    DllLoadError = LauncherDllLoadError.LoadFailed;
                    return;
                }

                IsLauncherDllLoaded = true;
                DllLoadError = LauncherDllLoadError.None;
            }
            catch (Exception ex)
            {
                DebugLog.Info("LauncherService", $"Exception while initializing LauncherService: {ex.Message}");
                IsLauncherDllLoaded = false;
                DllLoadError = LauncherDllLoadError.Exception;
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        [DllImport(DllName, CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        private static extern int LaunchGameAndInject(
            [MarshalAs(UnmanagedType.LPWStr)] string gamePath,
            [MarshalAs(UnmanagedType.LPWStr)] string dllPath,
            [MarshalAs(UnmanagedType.LPWStr)] string commandLineArgs,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder errorMessage,
            int errorMessageSize);

        public int LaunchGameAndInject(string gamePath, string dllPath, string commandLineArgs, out string errorMessage,
            out int processId)
        {
            if (!IsLauncherDllLoaded)
            {
                errorMessage = DllLoadError == LauncherDllLoadError.FileNotFound
                    ? "Launcher_DllNotFound".GetLocalized()
                    : "Launcher_DllNotLoaded".GetLocalized();
                processId = 0;
                return -1;
            }

            var errorBuffer = new StringBuilder(1024);

            int result = LaunchGameAndInject(gamePath, dllPath ?? "", commandLineArgs ?? "", errorBuffer,
                errorBuffer.Capacity);

            errorMessage = errorBuffer.ToString();

            if (result == 0 && int.TryParse(errorMessage, out int pid))
            {
                processId = pid;
                errorMessage = "";
            }
            else
            {
                processId = 0;
            }

            return result;
        }

    }
}
