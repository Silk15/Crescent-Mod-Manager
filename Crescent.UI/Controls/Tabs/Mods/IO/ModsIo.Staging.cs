using Crescent.Plugins;
using Silk.Utilities;

namespace Crescent.UI.Controls.Tabs
{
    public static partial class ModsIO
    {
        public static void CleanupStagingDirectory(PluginData plugin)
        {
            if (string.IsNullOrEmpty(plugin.StagingPath) || !Directory.Exists(plugin.StagingPath)) return;

            string archiveFolder = Path.Combine(plugin.StagingPath, PluginData.Archive);
            string manualFolder = Path.Combine(plugin.StagingPath, PluginData.Manual);
            string[] targetFolders = new[] { plugin.StagingPath, manualFolder };

            foreach (string folder in targetFolders)
            {
                if (!Directory.Exists(folder)) continue;

                string[] directories = Directory.GetDirectories(folder, "*", SearchOption.TopDirectoryOnly);
                for (int index = 0; index < directories.Length; index++)
                {
                    string directoryPath = directories[index];
                    string directoryName = Path.GetFileName(directoryPath);
                    if (directoryName.StartsWith('.') || IsPrivilegedFolder(directoryName)) continue;

                    string dotTruncatedName = Path.GetFileNameWithoutExtension(directoryName);
                    if (!string.IsNullOrEmpty(dotTruncatedName) && !IsPrivilegedFolder(dotTruncatedName) && !string.Equals(dotTruncatedName, directoryName, StringComparison.OrdinalIgnoreCase))
                    {
                        string truncatedSiblingPath = Path.Combine(folder, dotTruncatedName);
                        if (Directory.Exists(truncatedSiblingPath))
                        {
                            TryDeleteDirectoryRecursive(truncatedSiblingPath);
                            plugin.installedMods.RemoveAll(mod => string.Equals(RemoveArchiveExtension(mod.modName), dotTruncatedName, StringComparison.OrdinalIgnoreCase));
                            foreach (ProfileData profile in plugin.profiles)
                                profile.mods.RemoveAll(profileMod => string.Equals(RemoveArchiveExtension(profileMod.modName), dotTruncatedName, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                }

                string[] files = Directory.GetFiles(folder, "*.*", SearchOption.TopDirectoryOnly);
                for (int index = 0; index < files.Length; index++)
                {
                    string filePath = files[index];
                    string extension = Path.GetExtension(filePath).ToLower();
                    if (!extension.IsArchive()) continue;

                    string cleanFolderName = RemoveArchiveExtension(Path.GetFileName(filePath));
                    string expectedDirPath = Path.Combine(folder, cleanFolderName);
                    if (Directory.Exists(expectedDirPath))
                    {
                        try
                        {
                            if (!Directory.Exists(archiveFolder)) Directory.CreateDirectory(archiveFolder);
                            string archiveDestination = Path.Combine(archiveFolder, Path.GetFileName(filePath));
                            if (File.Exists(archiveDestination)) File.Delete(archiveDestination);
                            File.Move(filePath, archiveDestination);
                        }
                        catch (Exception exception)
                        {
                            Logger.Exception(exception);
                        }
                    }
                }
            }
        }

        public static List<string> GetModPaths(PluginData plugin)
        {
            List<string> modPaths = new();
            if (string.IsNullOrEmpty(plugin.StagingPath) || !Directory.Exists(plugin.StagingPath)) return modPaths;

            CleanupStagingDirectory(plugin);
            HashSet<string> addedCleanNames = new();

            bool HasExtractedCounterpart(string archivePath, string baseDirectory)
            {
                string expectedDirName = RemoveArchiveExtension(Path.GetFileName(archivePath));
                string expectedDirPath = Path.Combine(baseDirectory, expectedDirName);
                return Directory.Exists(expectedDirPath);
            }

            string manualFolder = Path.Combine(plugin.StagingPath, PluginData.Manual);
            if (Directory.Exists(manualFolder))
            {
                string[] directories = Directory.GetDirectories(manualFolder, "*", SearchOption.TopDirectoryOnly);
                foreach (string directory in directories)
                {
                    string directoryName = Path.GetFileName(directory);
                    if (directoryName.StartsWith('.') || IsPrivilegedFolder(directoryName)) continue;

                    string cleanName = RemoveArchiveExtension(directoryName);
                    if (addedCleanNames.Add(cleanName)) modPaths.Add(directory);
                }

                string[] manualFiles = Directory.GetFiles(manualFolder, "*.*", SearchOption.TopDirectoryOnly);
                foreach (string file in manualFiles)
                {
                    if (Path.GetExtension(file).ToLower().IsArchive() && !HasExtractedCounterpart(file, manualFolder))
                    {
                        string cleanName = RemoveArchiveExtension(Path.GetFileName(file));
                        if (addedCleanNames.Add(cleanName)) modPaths.Add(file);
                    }
                }
            }

            string[] rootDirectories = Directory.GetDirectories(plugin.StagingPath, "*", SearchOption.TopDirectoryOnly);
            foreach (string directory in rootDirectories)
            {
                string directoryName = Path.GetFileName(directory);
                if (directoryName.StartsWith('.') || IsPrivilegedFolder(directoryName)) continue;

                string cleanName = RemoveArchiveExtension(directoryName);
                if (addedCleanNames.Add(cleanName)) modPaths.Add(directory);
            }

            string[] rootFiles = Directory.GetFiles(plugin.StagingPath, "*.*", SearchOption.TopDirectoryOnly);
            foreach (string file in rootFiles)
            {
                if (Path.GetExtension(file).ToLower().IsArchive() && !HasExtractedCounterpart(file, plugin.StagingPath))
                {
                    string cleanName = RemoveArchiveExtension(Path.GetFileName(file));
                    if (addedCleanNames.Add(cleanName)) modPaths.Add(file);
                }
            }

            string archiveFolder = Path.Combine(plugin.StagingPath, PluginData.Archive);
            if (Directory.Exists(archiveFolder))
            {
                string[] archiveFiles = Directory.GetFiles(archiveFolder, "*.*", SearchOption.TopDirectoryOnly);
                foreach (string file in archiveFiles)
                {
                    if (Path.GetExtension(file).ToLower().IsArchive() && !HasExtractedCounterpart(file, plugin.StagingPath))
                    {
                        string cleanName = RemoveArchiveExtension(Path.GetFileName(file));
                        if (addedCleanNames.Add(cleanName)) modPaths.Add(file);
                    }
                }
            }

            return modPaths;
        }

        public static bool SyncMods(PluginData? pluginData, CancellationToken token)
        {
            if (pluginData == null) return false;

            List<string> modPaths = GetModPaths(pluginData);
            HashSet<string> archiveFiles = GetArchiveFileNames(pluginData);
            HashSet<string> validModNames = new();
            string manualDirectory = Path.Combine(pluginData.StagingPath, PluginData.Manual);

            for (int index = 0; index < modPaths.Count; index++)
            {
                string fileName = Path.GetFileName(modPaths[index]);
                validModNames.Add(fileName);
                validModNames.Add(RemoveArchiveExtension(fileName));
            }

            int removedCount = pluginData.installedMods.RemoveAll(mod =>
            {
                if (validModNames.Contains(mod.modName)) return false;
                string unzippedName = RemoveArchiveExtension(mod.modName);
                return !validModNames.Contains(unzippedName);
            });

            bool listChanged = removedCount > 0;

            for (int index = 0; index < modPaths.Count; index++)
            {
                if (token.IsCancellationRequested) return false;

                string filePath = modPaths[index];
                string diskName = Path.GetFileName(filePath);
                string strippedName = RemoveArchiveExtension(diskName);
                bool isManualPath = filePath.StartsWith(manualDirectory, StringComparison.OrdinalIgnoreCase);

                ModData? modData = pluginData.installedMods.Find(mod => string.Equals(mod.modName, diskName, StringComparison.OrdinalIgnoreCase) || string.Equals(RemoveArchiveExtension(mod.modName), strippedName, StringComparison.OrdinalIgnoreCase));
                string safeModName = GetModId(archiveFiles, diskName);
                if (modData == null)
                {
                    modData = new(pluginData, safeModName, filePath)
                    {
                        modName = safeModName,
                        isManual = isManualPath
                    };

                    pluginData.installedMods.Add(modData);
                    pluginData.OnModLoaded(modData);
                    listChanged = true;
                }
                else
                {
                    string previousModName = modData.modName;
                    bool pathChanged = !string.Equals(modData.filePath, filePath, StringComparison.OrdinalIgnoreCase);
                    modData.filePath = filePath;
                    modData.isManual = isManualPath;

                    if (!HasArchiveExtension(modData.modName))
                    {
                        modData.modName = safeModName;
                        if (!string.Equals(previousModName, safeModName, StringComparison.OrdinalIgnoreCase))
                        {
                            pluginData.ReplaceModId(previousModName, safeModName, modData);
                            listChanged = true;
                        }
                    }

                    if (pathChanged)
                    {
                        pluginData.OnModLoaded(modData);
                        listChanged = true;
                    }
                }

                SyncDeployment(pluginData, modData);
            }

            return listChanged;
        }
    }
}