using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace u5shell;

static class Program
{
	[STAThread]
	static int Main(string[] args)
	{
		string command = args.Length > 0 ? args[0] : "";
		try
		{
			if (command == "install" && args.Length == 2) return Install(new SecurityIdentifier(args[1]));
			if (command == "uninstall") return Uninstall();
			if (command == "run")
			{
				new Helper().Run();
				return 0; 
			}
		}
		catch (Exception)
		{
			return 1;
		}
		return 2;
	}

	static int Install(SecurityIdentifier user)
	{
		StopRunning();
		Directory.CreateDirectory(HelperProtocol.InstallFolder);
		File.Copy(Application.ExecutablePath, HelperProtocol.InstalledExe, true);

		var xml = Path.Combine(HelperProtocol.InstallFolder, "task.xml");
		File.WriteAllText(xml, TaskXml(user.Value), Encoding.Unicode);
		var result = Schtasks("/create /f /tn \"" + HelperProtocol.TaskName + "\" /xml \"" + xml + "\"");
		File.Delete(xml);
		return result;
	}

	static int Uninstall()
	{
		StopRunning();
		var result = Schtasks("/delete /f /tn \"" + HelperProtocol.TaskName + "\"");
		if (File.Exists(HelperProtocol.InstalledExe)) File.Delete(HelperProtocol.InstalledExe);
		if (Directory.Exists(HelperProtocol.InstallFolder) && Directory.GetFileSystemEntries(HelperProtocol.InstallFolder).Length == 0) Directory.Delete(HelperProtocol.InstallFolder);
		return result;
	}

	static void StopRunning()
	{
		foreach (Process p in Process.GetProcessesByName(HelperProtocol.ProcessName))
		{
			if (p.Id == Process.GetCurrentProcess().Id) continue;
			p.Kill();
			p.WaitForExit(3000);
		}
	}

	static int Schtasks(string arguments)
	{
		ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);
		psi.UseShellExecute = false;
		psi.CreateNoWindow = true;
		using (Process p = Process.Start(psi))
		{
			p.WaitForExit();
			
			return p.ExitCode;
		}
	} 

	static string TaskXml(string user)
	{
		return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n"
			+ "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
			+ "<RegistrationInfo><Description>Passes the Windows key and Alt+Tab to u5shell while an administrator window has the focus. Started by u5shell.</Description>"
			+ "<SecurityDescriptor>D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;" + user + ")</SecurityDescriptor></RegistrationInfo>"
			+ "<Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
			+ "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"
			+ "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled>"
			+ "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority></Settings>"
			+ "<Actions Context=\"Author\"><Exec><Command>\"" + HelperProtocol.InstalledExe + "\"</Command><Arguments>run</Arguments></Exec></Actions>"
			+ "</Task>";
	}
}