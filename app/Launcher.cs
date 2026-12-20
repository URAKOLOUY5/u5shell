using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace u5shell;

public static class Launcher
{
    public static Action<string> Log;

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string aumid, [MarshalAs(UnmanagedType.LPWStr)] string args, int options, out uint pid);
    }

    static void Run(string name, Action start)
    {
        Task.Run(delegate
        {
            try
            {
                start();
            }
            catch (Exception e)
            {
                if (Log != null) Log("start failed " + name + " " + e.Message);
            }
        });
    }

    // Launch Store apps by app ID
    public static void StoreApp(string aumid, string args)
    {
        Run(aumid, delegate
        {
            // Use the Settings URI to avoid activation timeouts
            if (aumid.StartsWith("windows.immersivecontrolpanel_", StringComparison.OrdinalIgnoreCase) && args.Length == 0)
            {
                var settings = new ProcessStartInfo("ms-settings:");
                settings.UseShellExecute = true;
                Process.Start(settings);
                return;
            }
            var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"));
            var manager = (IApplicationActivationManager)Activator.CreateInstance(type);
            uint pid;
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(aumid, args, 0, out pid));
        });
    }

    public static void Settings(string page) => Open("ms-settings:" + page, "", "", false);

    public static void Open(string path, string args, string folder, bool admin)
    {
        if (path.Length == 0) return;
        Run(path, delegate
        {
            var psi = new ProcessStartInfo(path, args);
            psi.UseShellExecute = true;
            psi.WorkingDirectory = folder.Length > 0 ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (admin) psi.Verb = "runas";
            Process.Start(psi);
        });
    }
}