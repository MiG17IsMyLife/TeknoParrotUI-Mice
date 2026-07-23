using System;
using System.Collections.Generic;
using System.IO;

namespace TeknoParrotUi.Helpers
{
    internal static class CgToolkitHelper
    {
        public const string MissingRuntimeWarning =
            "NVIDIA Cg Toolkit was not found.\n" +
            "It is recommended that you install Cg Toolkit before launching the game.\n\n" +
            "Do you want to continue?";

        public static bool IsRuntimeAvailable(string gameExecutablePath)
        {
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            AddDirectory(directories, Path.GetDirectoryName(gameExecutablePath));
            AddDirectory(directories, AppDomain.CurrentDomain.BaseDirectory);
            AddDirectory(directories, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LinuxLoader"));
            AddDirectory(directories, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "NVIDIA Corporation", "Cg", "bin"));
            AddDirectory(directories, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NVIDIA Corporation", "Cg", "bin"));

            AddPathDirectories(directories, Environment.GetEnvironmentVariable("PATH"));
            AddPathDirectories(directories, Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
            AddPathDirectories(directories, Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine));

            foreach (var directory in directories)
            {
                if (File.Exists(Path.Combine(directory, "cg.dll")) &&
                    File.Exists(Path.Combine(directory, "cgGL.dll")))
                {
                    return true;
                }
            }

            return false;
        }

        private static void AddPathDirectories(ISet<string> directories, string pathValue)
        {
            if (string.IsNullOrWhiteSpace(pathValue))
                return;

            foreach (var path in pathValue.Split(Path.PathSeparator))
                AddDirectory(directories, path);
        }

        private static void AddDirectory(ISet<string> directories, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                directories.Add(Path.GetFullPath(path.Trim().Trim('"')));
            }
            catch
            {
                // Ignore malformed PATH entries and continue checking valid locations.
            }
        }
    }
}
