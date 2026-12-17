using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Threading;
using Crescent.APIs.NexusMods;
using Crescent.Plugins;
using Crescent.UI.Controls.Toasts;
using Crescent.UI.Dialogs.Responses;
using Crescent.Versioning;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using Silk.Utilities;

namespace Crescent.UI.Nxm
{
    public static class NxmProtocolHandler
    {
        public const string PipeName = "Crescent_NXM_Pipe";
        public const string NxmSchemePrefix = "nxm://";
        public const string LocalPipeServerName = ".";
        public const string RegistryCommandKeyPath = @"Software\Classes\nxm\shell\open\command";
        public const string RegistryNxmRootKeyPath = @"Software\Classes\nxm";
        public const string RegistryDefaultIconSubKey = "DefaultIcon";
        public const string RegistryOpenCommandSubKey = @"shell\open\command";
        public const string RegistryProtocolDescription = "URL:NXM Protocol";
        public const string RegistryUrlProtocolValueName = "URL Protocol";
        public const string QueryParamKey = "key";
        public const string QueryParamExpires = "expires";
        public const string QueryParamUserId = "user_id";
        public const string ModNameFieldName = "name";
        public const string FilesArrayFieldName = "files";
        public const string FileIdFieldName = "file_id";
        public const string FileNameFieldName = "file_name";
        public const string CategoryIdFieldName = "category_id";
        public const string UploadedTimestampFieldName = "uploaded_timestamp";
        public const string UploadedTimeFieldName = "uploaded_time";
        public const string ConfirmationYesValue = "yes";

        private static readonly Regex NxmUriRegex = new(@"^nxm://([^/]+)/mods/(\d+)/files/(\d+)(?:\?(.*))?$", RegexOptions.IgnoreCase);

        private static readonly Regex NexusWebUrlRegex = new(@"nexusmods\.com/([^/]+)/mods/(\d+)", RegexOptions.IgnoreCase);

        private static readonly Regex FileIdQueryRegex = new(@"[?&]file_id=(\d+)", RegexOptions.IgnoreCase);

        private static CancellationTokenSource? pipeServerCancellation;
        public static event Action<PluginData>? onModDownloaded;

        #region Named Pipe & Windows Protocol Registration

        public static bool TryForwardToRunningInstance(string[] commandLineArgs)
        {
            string? nxmArgument = commandLineArgs.FirstOrDefault(argument => argument.StartsWith(NxmSchemePrefix, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(nxmArgument)) return false;
            try
            {
                using NamedPipeClientStream pipeClient = new(LocalPipeServerName, PipeName, PipeDirection.Out);

                pipeClient.Connect(400);
                byte[] messageBytes = Encoding.UTF8.GetBytes(nxmArgument);
                pipeClient.Write(messageBytes, 0, messageBytes.Length);
                pipeClient.Flush();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void StartPipeServer()
        {
            if (pipeServerCancellation != null) 
                return;

            pipeServerCancellation = new CancellationTokenSource();
            CancellationToken cancellationToken = pipeServerCancellation.Token;

            Task.Run(async () =>
            {
                await using NamedPipeServerStream pipeServer = new(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                Logger.Log($"[NXM] Pipe server listening on {PipeName}", false);

                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        await pipeServer.WaitForConnectionAsync(cancellationToken);
                        using StreamReader streamReader = new(pipeServer, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

                        string receivedMessage = await streamReader.ReadToEndAsync(cancellationToken);
                        Logger.Log($"[NXM] Pipe received: \"{receivedMessage}\"", false);

                        if (!string.IsNullOrWhiteSpace(receivedMessage))
                        {
                            string trimmedMessage = receivedMessage.Trim();
                            Dispatcher.UIThread.Post(() => DownloadUrlOrNxmAsync(trimmedMessage).FireAndForget());
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception exception)
                    {
                        Logger.Exception(exception);
                        await Task.Delay(500, cancellationToken);
                    }
                    finally
                    {
                        try
                        {
                            pipeServer.Disconnect();
                        }
                        catch { }
                    }
                }
            }, cancellationToken).FireAndForget();
        }

        public static bool RegisterProtocol(bool showToast = true)
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                string? executablePath = Environment.ProcessPath;
                if (string.IsNullOrEmpty(executablePath)) return false;

                using RegistryKey nxmRootKey = Registry.CurrentUser.CreateSubKey(RegistryNxmRootKeyPath);
                nxmRootKey.SetValue(string.Empty, RegistryProtocolDescription);
                nxmRootKey.SetValue(RegistryUrlProtocolValueName, string.Empty);

                using RegistryKey defaultIconKey = nxmRootKey.CreateSubKey(RegistryDefaultIconSubKey);
                defaultIconKey.SetValue(string.Empty, $"\"{executablePath}\",0");

                using RegistryKey commandKey = nxmRootKey.CreateSubKey(RegistryOpenCommandSubKey);
                commandKey.SetValue(string.Empty, $"\"{executablePath}\" \"%1\"");

                if (showToast) ToastManager.Show("NXM Protocol Registered", "Crescent is now your active mod manager", ToastType.Success, 3500);
                return true;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                if (showToast) ToastManager.Show("Registration Failed", "Could not register Crescent :(", ToastType.Error);
                return false;
            }
        }

        public static bool IsProtocolRegistered()
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using RegistryKey? commandKey = Registry.CurrentUser.OpenSubKey(RegistryCommandKeyPath);
                string? currentCommand = commandKey?.GetValue(string.Empty)?.ToString();
                string? executablePath = Environment.ProcessPath;

                return !string.IsNullOrEmpty(currentCommand) && !string.IsNullOrEmpty(executablePath) && currentCommand.Contains(executablePath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region URI & URL Parsing

        public static NxmLinkData? ParseNxmUri(string uriString)
        {
            Match match = NxmUriRegex.Match(uriString.Trim());
            if (!match.Success) return null;

            NxmLinkData linkData = new()
            {
                GameDomain = match.Groups[1].Value,
                ModId = match.Groups[2].Value,
                FileId = match.Groups[3].Value
            };

            string queryString = match.Groups[4].Value;
            if (!string.IsNullOrEmpty(queryString))
            {
                string[] queryPairs = queryString.Split('&', StringSplitOptions.RemoveEmptyEntries);
                for (int pairIndex = 0; pairIndex < queryPairs.Length; pairIndex++)
                {
                    string[] keyValuePair = queryPairs[pairIndex].Split('=', 2);
                    if (keyValuePair.Length != 2) continue;

                    string keyName = Uri.UnescapeDataString(keyValuePair[0]).ToLowerInvariant();
                    string keyValue = Uri.UnescapeDataString(keyValuePair[1]);

                    if (keyName == QueryParamKey) linkData.Key = keyValue;
                    else if (keyName == QueryParamExpires) linkData.Expires = keyValue;
                    else if (keyName == QueryParamUserId) linkData.UserId = keyValue;
                }
            }

            return linkData;
        }

        public static bool TryExtractNexusWebUrlInfo(string inputUrl, out string gameDomain, out string nexusId, out string specificFileId)
        {
            gameDomain = string.Empty;
            nexusId = string.Empty;
            specificFileId = string.Empty;

            Match webMatch = NexusWebUrlRegex.Match(inputUrl);
            if (!webMatch.Success) 
                return false;
            
            gameDomain = webMatch.Groups[1].Value;
            nexusId = webMatch.Groups[2].Value;

            Match fileParamMatch = FileIdQueryRegex.Match(inputUrl);
            if (fileParamMatch.Success) specificFileId = fileParamMatch.Groups[1].Value;
            return true;
        }

        private static PluginData? ResolvePluginForDomain(string gameDomain, PluginData? explicitPlugin = null)
        {
            if (explicitPlugin != null)
                return explicitPlugin;

            for (int pluginIndex = 0; pluginIndex < PluginData.InstalledPlugins.Count; pluginIndex++)
            {
                PluginData plugin = PluginData.InstalledPlugins[pluginIndex];
                string compactPluginName = plugin.Name.Replace(" ", string.Empty);

                if (string.Equals(plugin.API.Name, gameDomain, StringComparison.OrdinalIgnoreCase) || string.Equals(compactPluginName, gameDomain, StringComparison.OrdinalIgnoreCase))
                    return plugin;
            }

            return PluginData.InstalledPlugins.FirstOrDefault();
        }

        #endregion

        #region Download Orchestration

        public static async Task<bool> DownloadUrlOrNxmAsync(string inputUrl, PluginData? explicitPlugin = null)
        {
            if (string.IsNullOrWhiteSpace(inputUrl)) return false;
            if (inputUrl.StartsWith(NxmSchemePrefix, StringComparison.OrdinalIgnoreCase))
            {
                NxmLinkData? nxmData = ParseNxmUri(inputUrl);
                if (nxmData == null)
                {
                    ToastManager.Show("Invalid NXM Link", "Could not parse the provided nxm:// URI", ToastType.Error);
                    return false;
                }

                PluginData? targetPlugin = ResolvePluginForDomain(nxmData.GameDomain, explicitPlugin);
                if (targetPlugin == null)
                {
                    ToastManager.Show("Game Not Found", $"No installed plugin matches domain \"{nxmData.GameDomain}\"", ToastType.Error);
                    return false;
                }

                return await DownloadModWithRequirementsAsync(targetPlugin, nxmData.GameDomain, nxmData.ModId, nxmData.FileId, nxmData.Key, nxmData.Expires);
            }

            if (!TryExtractNexusWebUrlInfo(inputUrl, out string gameDomain, out string nexusId, out string specificFileId))
            {
                ToastManager.Show("Invalid URL", "Enter a valid Nexus Mods Url", ToastType.Error);
                return false;
            }

            PluginData? resolvedPlugin = ResolvePluginForDomain(gameDomain, explicitPlugin);
            if (resolvedPlugin == null)
            {
                ToastManager.Show("Game Not Found", $"No installed plugin matches \"{gameDomain}\"", ToastType.Error);
                return false;
            }

            return await DownloadModWithRequirementsAsync(resolvedPlugin, gameDomain, nexusId, specificFileId, nxmKey: string.Empty, nxmExpires: string.Empty);
        }

        public static async Task<bool> DownloadModWithRequirementsAsync(PluginData pluginData, string gameDomain, string rootNexusId, string rootFileId, string nxmKey, string nxmExpires)
        {
            if (string.IsNullOrEmpty(pluginData.StagingPath))
            {
                ToastManager.Show("Staging Path Missing", $"Set the staging folder for {pluginData.Name} in Settings first!", ToastType.Error);
                return false;
            }
            try
            {
                ToastManager.ShowProgress("Preparing Download", $"Fetching metadata for mod #{rootNexusId}...", pluginData.Name, 0, true);

                JObject? rootDetails = await NexusUtils.GetModDetailsJsonAsync(gameDomain, rootNexusId);
                string rootModName = rootDetails?[ModNameFieldName]?.ToString() ?? $"Mod {rootNexusId}";

                List<RequirementNode> requirementTree = await GetRequirementsAsync(gameDomain, rootNexusId, pluginData, depth: 0, visitedModIds: null, isRoot: true);

                List<RequirementNode> flatQueue = FlattenTree(requirementTree);
                List<RequirementNode> dependencies = flatQueue.Where(node => !string.Equals(node.NexusId, rootNexusId, StringComparison.OrdinalIgnoreCase)).ToList();

                if (dependencies.Count > 0 && Settings.Instance.confirmDependenciesBeforeInstall)
                {
                    bool installDependencies = await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        Window? mainWindow = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                        if (mainWindow == null) return true;

                        string dependencyListText = string.Join("\n", dependencies.Select(dep => $"• {dep.ModName}"));
                        string pluralSuffix = dependencies.Count == 1 ? string.Empty : "s";
                        string promptMessage = $"{rootModName} requires {dependencies.Count} additional mod{pluralSuffix}:\n\n" + $"{dependencyListText}\n\nInstall dependencies as well?";

                        ConfirmationDialog dialog = new("Install Dependencies?", promptMessage, showCrescentTextBox: false, defaultValue: ConfirmationYesValue);

                        await dialog.ShowDialog(mainWindow);
                        return dialog.InputText == ConfirmationYesValue;
                    });

                    if (!installDependencies)
                        flatQueue.RemoveAll(node => !string.Equals(node.NexusId, rootNexusId, StringComparison.OrdinalIgnoreCase));
                }

                int downloadedCount = 0;
                for (int queueIndex = 0; queueIndex < flatQueue.Count; queueIndex++)
                {
                    RequirementNode currentNode = flatQueue[queueIndex];
                    bool isRootNode = string.Equals(currentNode.NexusId, rootNexusId, StringComparison.OrdinalIgnoreCase);

                    string fileIdToDownload = isRootNode && !string.IsNullOrEmpty(rootFileId) ? rootFileId : string.Empty;
                    string fallbackFileName = $"{currentNode.ModName}-{currentNode.NexusId}{GithubUpdater.ArchiveExtension}";
                    if (string.IsNullOrEmpty(fileIdToDownload))
                    {
                        JObject? modFiles = await NexusUtils.GetModFilesJsonAsync(gameDomain, currentNode.NexusId);
                        JArray? filesArray = modFiles?[FilesArrayFieldName] as JArray;
                        JToken? targetFile = GetLatestVersion(filesArray);

                        if (targetFile != null)
                        {
                            fileIdToDownload = targetFile[FileIdFieldName]?.ToString() ?? string.Empty;
                            fallbackFileName = targetFile[FileNameFieldName]?.ToString() ?? fallbackFileName;
                        }
                    }

                    if (string.IsNullOrEmpty(fileIdToDownload))
                        continue;

                    string activeKey = isRootNode ? nxmKey : string.Empty;
                    string activeExpires = isRootNode ? nxmExpires : string.Empty;
                    string downloadUrl = await NexusUtils.GetDownloadUrlAsync(gameDomain, currentNode.NexusId, fileIdToDownload, activeKey, activeExpires);
                    if (string.IsNullOrEmpty(downloadUrl))
                        continue;

                    int itemNumber = queueIndex + 1;
                    int totalItems = flatQueue.Count;
                    Progress<double> itemProgress = new(percent =>
                    {
                        ToastManager.ShowProgress($"Downloading ({itemNumber}/{totalItems})", $"{currentNode.ModName} ({percent:0}%)", pluginData.Name, percent, false);
                    });

                    string? savedFilePath = await NexusUtils.DownloadFileAsync(downloadUrl, pluginData.StagingPath, fallbackFileName, itemProgress);
                    if (!string.IsNullOrEmpty(savedFilePath) && File.Exists(savedFilePath))
                    {
                        string savedFileName = Path.GetFileName(savedFilePath);
                        ModData newModData = new(pluginData, savedFileName, savedFilePath);

                        pluginData.installedMods.RemoveAll(existing => string.Equals(existing.modName, savedFileName, StringComparison.OrdinalIgnoreCase));
                        pluginData.installedMods.Add(newModData);

                        if (!string.Equals(pluginData.selectedProfileName, PluginData.Default, StringComparison.OrdinalIgnoreCase))
                        {
                            bool isAlreadyInProfile = pluginData.SelectedProfile.mods.Any(profileMod => string.Equals(profileMod.modName, savedFileName, StringComparison.OrdinalIgnoreCase));
                            if (!isAlreadyInProfile)
                            {
                                pluginData.SelectedProfile.mods.Add(new ProfileModData
                                {
                                    modName = savedFileName,
                                    isEnabled = true
                                });
                            }
                        }

                        pluginData.OnModLoaded(newModData);
                        downloadedCount++;
                    }
                }

                pluginData.SetLoadOrder();
                await pluginData.SaveAsync();
                if (downloadedCount == 0)
                {
                    ToastManager.CompleteProgress("Download Failed", $"Could not download files for {rootModName}! (Free accounts require clicking 'Mod Manager Download' on Nexus)", ToastType.Error, 5000, pluginData.Name);
                    return false;
                }

                int requirementCount = downloadedCount - 1;
                string requirementSuffix = requirementCount > 0 ? $" (+{requirementCount} requirement{(requirementCount == 1 ? string.Empty : "s")})" : string.Empty;

                ToastManager.CompleteProgress("Download Complete", $"Downloaded {rootModName}{requirementSuffix}", ToastType.Success, 4000, pluginData.Name);
                if (Settings.Instance.autoDeployOnDownload) 
                    await pluginData.Deploy();

                Dispatcher.UIThread.Post(() => onModDownloaded?.Invoke(pluginData));
                return true;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                ToastManager.CompleteProgress("Download Error", "An error occurred while downloading the mod :(", ToastType.Error, 4000, pluginData.Name);
                return false;
            }
        }

        #endregion

        #region Requirement Tree & File Selection

        private static async Task<List<RequirementNode>> GetRequirementsAsync(string gameDomain, string nexusId, PluginData pluginData, int depth, HashSet<string>? visitedModIds, bool isRoot)
        {
            visitedModIds ??= new HashSet<string>();
            List<RequirementNode> nodes = new();

            if (!visitedModIds.Add(nexusId))
                return nodes;

            if (!isRoot && pluginData.installedMods.Any(installedMod => string.Equals(installedMod.url.nexusId, nexusId, StringComparison.OrdinalIgnoreCase)))
                return nodes;

            JObject? modDetails = await NexusUtils.GetModDetailsJsonAsync(gameDomain, nexusId);
            string modName = modDetails?[ModNameFieldName]?.ToString() ?? $"Mod {nexusId}";

            RequirementNode currentNode = new()
            {
                NexusId = nexusId,
                ModName = modName,
                Depth = depth
            };

            List<string> requirementIds = await NexusUtils.GetRequirementIdsAsync(gameDomain, nexusId);
            for (int requirementIndex = 0; requirementIndex < requirementIds.Count; requirementIndex++)
            {
                List<RequirementNode> childNodes = await GetRequirementsAsync(gameDomain, requirementIds[requirementIndex], pluginData, depth + 1, visitedModIds, isRoot: false);
                for (int childIndex = 0; childIndex < childNodes.Count; childIndex++) 
                    currentNode.Children.Add(childNodes[childIndex]);
            }

            nodes.Add(currentNode);
            return nodes;
        }

        private static List<RequirementNode> FlattenTree(List<RequirementNode> rootNodes)
        {
            List<RequirementNode> flattenedList = new();
            for (int rootIndex = 0; rootIndex < rootNodes.Count; rootIndex++)
                FlattenRecursive(rootNodes[rootIndex], flattenedList);

            return flattenedList;
            
            static void FlattenRecursive(RequirementNode node, List<RequirementNode> targetList)
            {
                for (int childIndex = 0; childIndex < node.Children.Count; childIndex++) 
                    FlattenRecursive(node.Children[childIndex], targetList);
                    
                if (!targetList.Any(existing => string.Equals(existing.NexusId, node.NexusId, StringComparison.OrdinalIgnoreCase)))
                    targetList.Add(node);
            }
        }

        public static JToken? GetLatestVersion(JArray? filesArray)
        {
            if (filesArray == null || filesArray.Count == 0)
                return null;

            IEnumerable<JToken> mainCategoryFiles = filesArray.Where(fileToken => fileToken[CategoryIdFieldName]?.Value<int>() == 1);
            JToken? latestMainFile = mainCategoryFiles.OrderByDescending(GetFileSortScore).FirstOrDefault();
            return latestMainFile ?? filesArray.OrderByDescending(GetFileSortScore).FirstOrDefault() ?? filesArray[0];
            static long GetFileSortScore(JToken fileToken)
            {
                JToken? timeToken = fileToken[UploadedTimestampFieldName] ?? fileToken[UploadedTimeFieldName];
                if (timeToken != null && timeToken.Type != JTokenType.Null)
                {
                    if (timeToken.Type == JTokenType.Date)
                        return timeToken.Value<DateTime>().Ticks;

                    if (long.TryParse(timeToken.ToString(), out long parsedTimestamp)) 
                        return parsedTimestamp;
                }

                JToken? fileIdToken = fileToken[FileIdFieldName];
                if (fileIdToken != null && fileIdToken.Type != JTokenType.Null && long.TryParse(fileIdToken.ToString(), out long parsedFileId)) return parsedFileId;
                return 0;
            }
        }

        #endregion
    }
}