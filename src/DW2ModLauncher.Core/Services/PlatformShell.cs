using System;
using System.Diagnostics;
using System.IO;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>OS-level "open this for the user" actions, so UI code never shells out to explorer.exe directly.</summary>
    public interface IPlatformShell
    {
        void OpenFolder(string path);
        void OpenFile(string path);
        /// <summary>Opens the file in the program registered for editing it; where there is none, in the one that opens it.</summary>
        void EditFile(string path);
        void OpenUrl(string url);
        /// <summary>Opens the file's folder with the file selected (Windows); systems that cannot select a file open the folder.</summary>
        void RevealFile(string path);
    }

    public static class PlatformShell
    {
        public static IPlatformShell Create()
        {
            return OperatingSystem.IsWindows() ? new WindowsShell() : new XdgShell();
        }
    }

    internal sealed class WindowsShell : IPlatformShell
    {
        public void OpenFolder(string path)
        {
            // explorer.exe's own argument parsing silently falls back to its default folder
            // (observed: opens Documents) on a path with a mix of '/' and '\' separators -
            // e.g. GameRoot-derived paths like "c:/program files (x86)/steam\steamapps\..."
            // (settings.GameRoot itself can be stored that way; ManagedModsRoot inherits it).
            // .NET's own Directory.Exists/Process.Start tolerate the mix fine, so this went
            // unnoticed until explorer.exe itself had to parse it. Path.GetFullPath
            // canonicalizes to all-backslash on Windows, which explorer.exe parses correctly.
            Process.Start("explorer.exe", "\"" + Path.GetFullPath(path) + "\"");
        }

        public void OpenFile(string path)
        {
            ProcessStartInfo start = new ProcessStartInfo();
            start.FileName = path;
            start.WorkingDirectory = Path.GetDirectoryName(path);
            start.UseShellExecute = true;
            Process.Start(start);
        }

        public void EditFile(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.GetFullPath(path)) { Verb = "edit", UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                OpenFile(path); // no "edit" verb for this file type
            }
        }

        public void OpenUrl(string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        public void RevealFile(string path)
        {
            Process.Start("explorer.exe", "/select,\"" + Path.GetFullPath(path) + "\"");
        }
    }

    /// <summary>Linux (and other freedesktop-style systems): everything goes through xdg-open.</summary>
    internal sealed class XdgShell : IPlatformShell
    {
        public void OpenFolder(string path) { XdgOpen(Path.GetFullPath(path)); }
        public void OpenFile(string path) { XdgOpen(path); }
        public void EditFile(string path) { XdgOpen(path); }
        public void OpenUrl(string url) { XdgOpen(url); }
        public void RevealFile(string path) { XdgOpen(Path.GetDirectoryName(Path.GetFullPath(path))); }

        private static void XdgOpen(string target)
        {
            ProcessStartInfo start = new ProcessStartInfo("xdg-open");
            start.ArgumentList.Add(target);
            start.UseShellExecute = false;
            Process.Start(start);
        }
    }
}
