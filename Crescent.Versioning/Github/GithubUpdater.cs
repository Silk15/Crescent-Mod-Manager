using System.Diagnostics;
using System.IO.Compression;
using Silk.Utilities;

namespace Crescent.Versioning
{
    public class GithubUpdater
    {
        public const string UpdatesFolderName = "Updates";
        public const string ExtractedFolderName = "extracted";
        public const string ParentDirectoryRelative = "..";
        public const string AllFilesSearchPattern = "*.*";
        public const string ArchiveExtension = ".zip";

        public static Version? AvailableManagerUpdate { get; set; }

        public static string StagingRootPath => Path.Combine(Runtime.DataPath, UpdatesFolderName);
        public static string InstallRootPath => Path.GetFullPath(Path.Combine(Runtime.ManagedPath, ParentDirectoryRelative));

        #region Update Checking & Installation

        public static async Task<Version?> CheckManagerUpdateAsync()
        {
            Version? latestRelease = await GithubClient.GetLatestReleaseAsync();
            if (latestRelease != null && Version.IsNewerVersion(latestRelease.version, Runtime.Current.Version))
            {
                AvailableManagerUpdate = latestRelease;
                return latestRelease;
            }

            AvailableManagerUpdate = null;
            return null;
        }

        public static async Task<bool> InstallBufferAsync(byte[] archiveBytes, string packageName, string targetDirectory)
        {
            string tempRootDirectory = string.Empty;
            try
            {
                if (!Directory.Exists(StagingRootPath))
                    Directory.CreateDirectory(StagingRootPath);

                string tempArchivePath = Path.Combine(StagingRootPath, $"{packageName}_{Guid.NewGuid():N}{ArchiveExtension}");
                await File.WriteAllBytesAsync(tempArchivePath, archiveBytes);

                string unwrappedSourceDirectory = ExtractToTemp(tempArchivePath, out tempRootDirectory);
                File.Delete(tempArchivePath);

                CopyContents(unwrappedSourceDirectory, targetDirectory);
                return true;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempRootDirectory) && Directory.Exists(tempRootDirectory))
                    Directory.Delete(tempRootDirectory, recursive: true);
            }
        }

        public static async Task<bool> UpdateAsync(Version release, Action<long, long>? onDownloadProgress = null, Action<string>? onStageStatus = null)
        {
            try
            {
                if (Directory.Exists(StagingRootPath))
                    Directory.Delete(StagingRootPath, recursive: true);

                Directory.CreateDirectory(StagingRootPath);
                string archivePath = Path.Combine(StagingRootPath, release.assetName);

                bool isDownloaded = await GithubClient.DownloadFileAsync(release.downloadUrl, archivePath, onDownloadProgress);

                if (!isDownloaded || !File.Exists(archivePath))
                    return false;

                onStageStatus?.Invoke("Extracting update package...");
                string unwrappedSourceDirectory = ExtractToTemp(archivePath, out _);
                File.Delete(archivePath);

                await VersionTracker.Instance.StagePendingUpdateAsync(release);
                onStageStatus?.Invoke($"Restarting into Crescent {release.version}");
                await Task.Delay(600);

                RestartApplication(unwrappedSourceDirectory, InstallRootPath);
                return true;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return false;
            }
        }

        #endregion

        #region File Operations & Restart

        public static string ExtractToTemp(string archiveFilePath, out string tempRootDirectory)
        {
            tempRootDirectory = Path.Combine(StagingRootPath, Guid.NewGuid().ToString("N"));
            string extractDirectory = Path.Combine(tempRootDirectory, ExtractedFolderName);
            Directory.CreateDirectory(extractDirectory);

            ZipFile.ExtractToDirectory(archiveFilePath, extractDirectory, overwriteFiles: true);

            string[] subDirectories = Directory.GetDirectories(extractDirectory);
            string[] subFiles = Directory.GetFiles(extractDirectory);

            if (subDirectories.Length == 1 && subFiles.Length == 0)
                return subDirectories[0];

            return extractDirectory;
        }

        public static void CopyContents(string sourceDirectory, string targetDirectory)
        {
            if (!Directory.Exists(targetDirectory))
                Directory.CreateDirectory(targetDirectory);

            string[] allFiles = Directory.GetFiles(sourceDirectory, AllFilesSearchPattern, SearchOption.AllDirectories);
            for (int fileIndex = 0; fileIndex < allFiles.Length; fileIndex++)
            {
                string sourceFilePath = allFiles[fileIndex];
                string relativePath = Path.GetRelativePath(sourceDirectory, sourceFilePath);
                string destinationFilePath = Path.Combine(targetDirectory, relativePath);
                string? destinationFolder = Path.GetDirectoryName(destinationFilePath);

                if (!string.IsNullOrEmpty(destinationFolder) && !Directory.Exists(destinationFolder)) Directory.CreateDirectory(destinationFolder);
                File.Copy(sourceFilePath, destinationFilePath, overwrite: true);
            }
        }

        public static void RestartApplication(string sourceDirectory, string destinationDirectory)
        {
            string executablePath = Environment.ProcessPath!;
            int currentProcessId = Environment.ProcessId;

            string powerShellScript = $"Wait-Process -Id {currentProcessId} -ErrorAction SilentlyContinue; " + $"Start-Sleep -Milliseconds 400; " + $"Copy-Item -Path '{sourceDirectory}\\*' -Destination '{destinationDirectory}' -Recurse -Force; " + $"Remove-Item -Path '{StagingRootPath}' -Recurse -Force -ErrorAction SilentlyContinue; " + $"Start-Process -FilePath '{executablePath}'";
            ProcessStartInfo startInfo = new("powershell.exe")
            {
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{powerShellScript}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };

            Process.Start(startInfo);
            Runtime.Exit(0);
        }

        #endregion
    }
}