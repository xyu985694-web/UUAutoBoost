using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace UUAutoBoost
{
    public static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "UUAutoBoost";
        private const string TaskName = "UUAutoBoost";

        public static bool IsRunningAsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool IsAutoStartEnabled()
        {
            return IsScheduledTaskPresent();
        }

        public static bool SetAutoStart(bool enable, out string error)
        {
            error = "";
            try
            {
                RemoveLegacyRegistryAutoStart();

                if (enable)
                {
                    return CreateScheduledTask(out error);
                }
                else
                {
                    if (!IsScheduledTaskPresent())
                    {
                        return true;
                    }
                    return RunSchtasks(string.Format("/Delete /TN \"{0}\" /F", TaskName), out error);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryRestartAsAdministrator(out string error)
        {
            error = "";
            try
            {
                string exePath = Assembly.GetExecutingAssembly().Location;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exePath;
                psi.Arguments = "--restart";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WorkingDirectory = Path.GetDirectoryName(exePath);
                Process.Start(psi);
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // 1223 = ERROR_CANCELLED (user clicked No on UAC)
                error = ex.NativeErrorCode == 1223 ? "已取消管理员授权" : ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool IsScheduledTaskPresent()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "schtasks.exe";
                psi.Arguments = string.Format("/Query /TN \"{0}\"", TaskName);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        return false;
                    }
                    if (!proc.WaitForExit(5000))
                    {
                        try { proc.Kill(); } catch { }
                        return false;
                    }
                    return proc.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool CreateScheduledTask(out string error)
        {
            error = "";
            string exePath = Assembly.GetExecutingAssembly().Location;
            string exeDir = Path.GetDirectoryName(exePath) ?? "";
            string userId = "";
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                userId = id.Name;
            }

            string xml = string.Format(
@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>UU 自动加速助手（以最高权限静默启动，避免拉起 UU 加速器时弹出 UAC）</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{0}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{0}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{1}</Command>
      <Arguments>--minimized</Arguments>
      <WorkingDirectory>{2}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>",
                SecurityElement.Escape(userId),
                SecurityElement.Escape(exePath),
                SecurityElement.Escape(exeDir));

            string tempXml = Path.Combine(Path.GetTempPath(), "UUAutoBoost_Task_" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(tempXml, xml, Encoding.Unicode);
                return RunSchtasks(string.Format("/Create /TN \"{0}\" /XML \"{1}\" /F", TaskName, tempXml), out error);
            }
            finally
            {
                try
                {
                    if (File.Exists(tempXml))
                    {
                        File.Delete(tempXml);
                    }
                }
                catch { }
            }
        }

        private static bool RunSchtasks(string arguments, out string error)
        {
            error = "";
            try
            {
                bool elevated = IsRunningAsAdministrator();
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "schtasks.exe";
                psi.Arguments = arguments;

                if (elevated)
                {
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                }
                else
                {
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                }

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        error = "无法启动 Windows 任务计划程序 (schtasks.exe)";
                        return false;
                    }

                    string stderr = "";
                    if (elevated)
                    {
                        stderr = proc.StandardError.ReadToEnd();
                    }

                    if (!proc.WaitForExit(15000))
                    {
                        try { proc.Kill(); } catch { }
                        error = "执行任务计划程序超时";
                        return false;
                    }

                    if (proc.ExitCode != 0)
                    {
                        error = string.IsNullOrWhiteSpace(stderr)
                            ? string.Format("任务计划程序返回错误码 {0}", proc.ExitCode)
                            : stderr.Trim();
                        return false;
                    }
                    return true;
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                error = ex.NativeErrorCode == 1223 ? "已取消管理员授权（创建免 UAC 计划任务需要授权一次）" : ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void RemoveLegacyRegistryAutoStart()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key != null && key.GetValue(ValueName) != null)
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch { }
        }
    }
}
