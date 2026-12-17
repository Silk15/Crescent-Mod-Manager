using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Silk.Utilities;

namespace Crescent.APIs.NexusMods
{
    public static class NexusUtils
    {
        public const string GraphQlEndpointUrl = "https://api.nexusmods.com/v2/graphql";
        public const string RestApiBaseUrl = "https://api.nexusmods.com/v1";
        public const string JsonMediaType = "application/json";
        public const string CacheFolderName = ".cache";
        public const string DefaultArchiveExtension = ".zip";
        public const string FallbackDownloadFileName = "mod_download";

        public const string ApiKeyHeaderName = "apikey";
        public const string UserAgentHeaderName = "User-Agent";
        public const string AcceptHeaderName = "Accept";
        public const string HourlyRemainingHeaderName = "X-RL-Hourly-Remaining";
        public const string DailyRemainingHeaderName = "X-RL-Daily-Remaining";
        public const string HourlyResetHeaderName = "X-RL-Hourly-Reset";

        public const string IsPremiumFieldName = "is_premium";
        public const string DataFieldName = "data";
        public const string NameFieldName = "name";
        public const string UriFieldName = "URI";
        public const string ModIdFieldName = "modId";
        public const string DomainNameFieldName = "domainName";
        public const string ThumbnailUrlFieldName = "thumbnailUrl";
        public const string PictureUrlFieldName = "pictureUrl";
        public const string VersionFieldName = "version";
        public const string DownloadsFieldName = "downloads";
        public const string EndorsementsFieldName = "endorsements";
        public const string FileSizeFieldName = "fileSize";
        public const string CreatedAtFieldName = "createdAt";
        public const string UpdatedAtFieldName = "updatedAt";
        public const string GameObjectFieldName = "game";
        public const string ModCategoryObjectFieldName = "modCategory";
        public const string UploaderObjectFieldName = "uploader";
        public const string AvatarFieldName = "avatar";
        public const string ExternalRequirementFieldName = "externalRequirement";
        public const string ModNameFieldName = "modName";
        public const string NotesFieldName = "notes";
        public const string UrlFieldName = "url";
        public const string RequirementNodesPath = "data.legacyModsByDomain.nodes[0].modRequirements.nexusRequirements.nodes";
        public const string BrowseModNodesPath = "data.mods.nodes";

        public const string OutputModIdKey = "mod_id";
        public const string OutputDomainNameKey = "domain_name";
        public const string OutputGameNameKey = "game_name";
        public const string OutputNameKey = "name";
        public const string OutputSummaryKey = "summary";
        public const string OutputPictureUrlKey = "picture_url";
        public const string OutputVersionKey = "version";
        public const string OutputAuthorKey = "author";
        public const string OutputAuthorAvatarKey = "author_avatar";
        public const string OutputCategoryNameKey = "category_name";
        public const string OutputEndorsementCountKey = "endorsement_count";
        public const string OutputModDownloadsKey = "mod_downloads";
        public const string OutputFileSizeKey = "file_size";
        public const string OutputCreatedTimeKey = "created_time";
        public const string OutputUpdatedTimeKey = "updated_time";

        public const string CategoryTrending = "Trending";
        public const string CategoryUpdated = "Updated";
        public const string CategoryPopular = "Popular";
        public const string CategoryNew = "New";
        public const string CategorySurprise = "Surprise";
        public const string PeriodAllTime = "All Time";
        public const string PeriodTwentyFourHours = "24 Hours";
        public const string PeriodSevenDays = "7 Days";
        public const string PeriodFourteenDays = "14 Days";
        public const string PeriodThirtyDays = "30 Days";
        public const string PeriodOneYear = "1 Year";

        #region State, Concurrency & Caches

        private static readonly HttpClient SharedHttpClient = new()
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        private static readonly SemaphoreSlim ApiConcurrencyGate = new(3, 3);
        private static readonly SemaphoreSlim ImageDownloadGate = new(4, 4);

        private static readonly ConcurrentDictionary<string, JObject> ModDetailsMemoryCache = new();
        private static readonly ConcurrentDictionary<string, Task<JObject?>> InFlightDetailsRequests = new();
        private static readonly ConcurrentDictionary<string, Task<string?>> InFlightThumbnailRequests = new();
        public static readonly ConcurrentDictionary<string, string> GameStagingPaths = new();

        public static readonly List<string> GenerativeAiTags = new()
        {
            "AI-Generated Content",
            "AI Assisted",
            "AI Media"
        };

        private static DateTimeOffset rateLimitResetTime = DateTimeOffset.MinValue;
        private static int hourlyRemaining = int.MaxValue;
        private static int dailyRemaining = int.MaxValue;

        public static bool IsRateLimited => DateTimeOffset.UtcNow < rateLimitResetTime || (hourlyRemaining <= 0 && dailyRemaining <= 0);

        public static bool IsPremiumUser => NexusAuthenticator.UserProfile?[IsPremiumFieldName]?.ToObject<bool>() ?? false;

        #endregion

        #region URL & Endpoint Builders

        public static string BuildModFilesEndpointUrl(string gameDomain, string nexusId) => $"{RestApiBaseUrl}/games/{gameDomain}/mods/{nexusId}/files.json";

        public static string BuildModDetailsEndpointUrl(string gameDomain, string nexusId) => $"{RestApiBaseUrl}/games/{gameDomain}/mods/{nexusId}.json";

        public static string BuildDownloadLinkEndpointUrl(string gameDomain, string nexusId, string fileId, string? nxmKey = null, string? nxmExpires = null)
        {
            string querySuffix = !string.IsNullOrEmpty(nxmKey) && !string.IsNullOrEmpty(nxmExpires) ? $"?key={Uri.EscapeDataString(nxmKey)}&expires={Uri.EscapeDataString(nxmExpires)}" : string.Empty;
            return $"{RestApiBaseUrl}/games/{gameDomain}/mods/{nexusId}/files/{fileId}/download_link.json{querySuffix}";
        }

        public static bool TryParseNexusUrl(string input, string fallbackDomain, out string gameDomain, out string nexusId)
        {
            gameDomain = fallbackDomain;
            nexusId = string.Empty;
            if (string.IsNullOrWhiteSpace(input)) 
                return false;

            string trimmedInput = input.Trim();
            if (int.TryParse(trimmedInput, out _))
            {
                nexusId = trimmedInput;
                return true;
            }

            Match nxmMatch = Regex.Match(trimmedInput, @"^nxm://([^/]+)/mods/(\d+)", RegexOptions.IgnoreCase);
            if (nxmMatch.Success)
            {
                gameDomain = nxmMatch.Groups[1].Value;
                nexusId = nxmMatch.Groups[2].Value;
                return true;
            }

            Match webMatch = Regex.Match(trimmedInput, @"nexusmods\.com/([^/]+)/mods/(\d+)", RegexOptions.IgnoreCase);
            if (webMatch.Success)
            {
                gameDomain = webMatch.Groups[1].Value;
                nexusId = webMatch.Groups[2].Value;
                return true;
            }

            return false;
        }

        #endregion

        #region HTTP & GraphQL Transport

        public static HttpRequestMessage CreateApiRequest(HttpMethod method, string requestUri)
        {
            HttpRequestMessage requestMessage = new(method, requestUri);
            if (!string.IsNullOrEmpty(NexusAuthenticator.ApiKey?.key))
                requestMessage.Headers.Add(ApiKeyHeaderName, NexusAuthenticator.ApiKey.key);

            requestMessage.Headers.Add(UserAgentHeaderName, $"CrescentModManager/{Runtime.Current.Version}");
            requestMessage.Headers.Add(AcceptHeaderName, JsonMediaType);
            return requestMessage;
        }

        private static async Task<HttpResponseMessage?> SendApiRequestAsync(HttpMethod method, string requestUri, HttpContent? content = null)
        {
            if (IsRateLimited) return null;
            await ApiConcurrencyGate.WaitAsync();
            try
            {
                if (IsRateLimited) return null;
                using HttpRequestMessage requestMessage = CreateApiRequest(method, requestUri);
                if (content != null) requestMessage.Content = content;

                HttpResponseMessage responseMessage = await SharedHttpClient.SendAsync(requestMessage);
                UpdateRateLimits(responseMessage);
                return responseMessage;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return null;
            }
            finally
            {
                ApiConcurrencyGate.Release();
            }
        }

        public static async Task<JObject?> QueryGraphQlAsync(string query, object variables)
        {
            string serializedPayload = JsonConvert.SerializeObject(new {query, variables});
            using StringContent requestContent = new(serializedPayload, Encoding.UTF8, JsonMediaType);
            using HttpResponseMessage? responseMessage = await SendApiRequestAsync(HttpMethod.Post, GraphQlEndpointUrl, requestContent);
            if (responseMessage == null || !responseMessage.IsSuccessStatusCode)
                return null;

            string responseBody = await responseMessage.Content.ReadAsStringAsync();
            JObject parsedResponse = JObject.Parse(responseBody);
            return parsedResponse[DataFieldName] is JObject ? parsedResponse : null;
        }

        private static void UpdateRateLimits(HttpResponseMessage responseMessage)
        {
            if (responseMessage.Headers.TryGetValues(HourlyRemainingHeaderName, out IEnumerable<string>? hourlyValues) && int.TryParse(hourlyValues.FirstOrDefault(), out int parsedHourly))
                hourlyRemaining = parsedHourly;

            if (responseMessage.Headers.TryGetValues(DailyRemainingHeaderName, out IEnumerable<string>? dailyValues) && int.TryParse(dailyValues.FirstOrDefault(), out int parsedDaily))
                dailyRemaining = parsedDaily;

            if (responseMessage.StatusCode == HttpStatusCode.TooManyRequests || (hourlyRemaining <= 0 && dailyRemaining <= 0))
            {
                DateTimeOffset resetTime = DateTimeOffset.UtcNow.AddMinutes(5);
                if (responseMessage.Headers.TryGetValues(HourlyResetHeaderName, out IEnumerable<string>? resetValues) && DateTimeOffset.TryParse(resetValues.FirstOrDefault(), out DateTimeOffset parsedReset))
                    resetTime = parsedReset;

                rateLimitResetTime = resetTime;
                Logger.Warn($"Nexus API Rate Limit Reached:" + 
                            $"\n  Hourly remaining: [{hourlyRemaining}]" + 
                            $"\n  Daily remaining:  [{dailyRemaining}]" + 
                            $"\n  Reset time:       [{rateLimitResetTime}]");
            }
        }

        #endregion

        #region Caching & Thumbnails

        private static string? GetCacheDirectory(string gameDomain)
        {
            if (!GameStagingPaths.TryGetValue(gameDomain, out string? stagingPath) || string.IsNullOrEmpty(stagingPath) || !Directory.Exists(stagingPath))
                return null;

            string cacheDirectory = Path.Combine(stagingPath, CacheFolderName);
            if (!Directory.Exists(cacheDirectory)) Directory.CreateDirectory(cacheDirectory);
            return cacheDirectory;
        }

        private static void CacheModDetails(string gameDomain, string nexusId, JObject details)
        {
            if (string.IsNullOrEmpty(gameDomain) || string.IsNullOrEmpty(nexusId))
                return;

            string cacheKey = BuildModCacheKey(gameDomain, nexusId);
            ModDetailsMemoryCache[cacheKey] = details;

            string? cacheDirectory = GetCacheDirectory(gameDomain);
            if (string.IsNullOrEmpty(cacheDirectory)) return;
            try
            {
                string cacheFilePath = Path.Combine(cacheDirectory, $"{nexusId}.json");
                File.WriteAllText(cacheFilePath, details.ToString());
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
            }
        }

        private static string BuildModCacheKey(string gameDomain, string nexusId) => $"{gameDomain}:{nexusId}";

        public static async Task<string?> GetCachedThumbnailPathAsync(string gameDomain, string nexusId, string? pictureUrl)
        {
            if (string.IsNullOrEmpty(gameDomain) || string.IsNullOrEmpty(nexusId) || string.IsNullOrEmpty(pictureUrl))
                return null;

            string? cacheDirectory = GetCacheDirectory(gameDomain);
            if (string.IsNullOrEmpty(cacheDirectory))
                return null;

            string cacheFilePath = Path.Combine(cacheDirectory, $"{nexusId}.img");
            if (File.Exists(cacheFilePath) && new FileInfo(cacheFilePath).Length > 0)
                return cacheFilePath;

            string cacheKey = BuildModCacheKey(gameDomain, nexusId);
            Task<string?> downloadTask = InFlightThumbnailRequests.GetOrAdd(cacheKey, _ => DownloadThumbnailInternalAsync(pictureUrl, cacheFilePath));
            try
            {
                return await downloadTask;
            }
            finally
            {
                InFlightThumbnailRequests.TryRemove(cacheKey, out _);
            }
        }

        private static async Task<string?> DownloadThumbnailInternalAsync(string pictureUrl, string cacheFilePath)
        {
            await ImageDownloadGate.WaitAsync();
            try
            {
                if (File.Exists(cacheFilePath) && new FileInfo(cacheFilePath).Length > 0)
                    return cacheFilePath;

                using HttpResponseMessage responseMessage = await SharedHttpClient.GetAsync(pictureUrl, HttpCompletionOption.ResponseHeadersRead);
                if (!responseMessage.IsSuccessStatusCode) 
                    return null;

                byte[] imageBytes = await responseMessage.Content.ReadAsByteArrayAsync();
                if (imageBytes.Length == 0) return null;
                
                string tempFilePath = $"{cacheFilePath}.tmp";
                await File.WriteAllBytesAsync(tempFilePath, imageBytes);
                File.Move(tempFilePath, cacheFilePath, overwrite: true);
                return cacheFilePath;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return null;
            }
            finally
            {
                ImageDownloadGate.Release();
            }
        }

        #endregion

        #region Mod Metadata & Downloads

        public static async Task<JObject?> GetModFilesJsonAsync(string gameDomain, string nexusId)
        {
            if (string.IsNullOrEmpty(gameDomain) || string.IsNullOrEmpty(nexusId) || string.IsNullOrEmpty(NexusAuthenticator.ApiKey?.key))
                return null;

            string requestUrl = BuildModFilesEndpointUrl(gameDomain, nexusId);
            using HttpResponseMessage? responseMessage = await SendApiRequestAsync(HttpMethod.Get, requestUrl);
            if (responseMessage == null || !responseMessage.IsSuccessStatusCode)
                return null;

            return JObject.Parse(await responseMessage.Content.ReadAsStringAsync());
        }

        public static async Task<string?> GetModNameAsync(string gameDomain, string modId)
        {
            JObject? modDetails = await GetModDetailsJsonAsync(gameDomain, modId);
            return modDetails?[NameFieldName]?.ToString();
        }

        public static async Task<string> GetDownloadUrlAsync(string gameDomain, string nexusId, string fileId, string? nxmKey = null, string? nxmExpires = null)
        {
            if (string.IsNullOrEmpty(gameDomain) || string.IsNullOrEmpty(nexusId) || string.IsNullOrEmpty(fileId) || string.IsNullOrEmpty(NexusAuthenticator.ApiKey?.key))
                return string.Empty;

            string downloadLinkUrl = BuildDownloadLinkEndpointUrl(gameDomain, nexusId, fileId, nxmKey, nxmExpires);
            using HttpResponseMessage? responseMessage = await SendApiRequestAsync(HttpMethod.Get, downloadLinkUrl);
            if (responseMessage == null || !responseMessage.IsSuccessStatusCode)
                return string.Empty;

            JArray downloadLinks = JArray.Parse(await responseMessage.Content.ReadAsStringAsync());
            return (downloadLinks.FirstOrDefault() as JObject)?[UriFieldName]?.ToString() ?? string.Empty;
        }

        public static async Task<JObject?> GetModDetailsJsonAsync(string gameDomain, string nexusId)
        {
            if (string.IsNullOrEmpty(gameDomain) || string.IsNullOrEmpty(nexusId))
                return null;

            string cacheKey = BuildModCacheKey(gameDomain, nexusId);
            if (ModDetailsMemoryCache.TryGetValue(cacheKey, out JObject? cachedDetails))
                return cachedDetails;

            string? cacheDirectory = GetCacheDirectory(gameDomain);
            string? cacheFilePath = !string.IsNullOrEmpty(cacheDirectory) ? Path.Combine(cacheDirectory, $"{nexusId}.json") : null;

            if (!string.IsNullOrEmpty(cacheFilePath) && File.Exists(cacheFilePath))
            {
                try
                {
                    DateTime lastWriteUtc = File.GetLastWriteTimeUtc(cacheFilePath);
                    bool isCacheFresh = DateTime.UtcNow - lastWriteUtc < TimeSpan.FromHours(12);
                    bool cannotRefresh = IsRateLimited || string.IsNullOrEmpty(NexusAuthenticator.ApiKey?.key);
                    if (isCacheFresh || cannotRefresh)
                    {
                        JObject parsedCache = JObject.Parse(await File.ReadAllTextAsync(cacheFilePath));
                        ModDetailsMemoryCache[cacheKey] = parsedCache;
                        return parsedCache;
                    }
                }
                catch (Exception exception)
                {
                    Logger.Exception(exception);
                }
            }

            if (string.IsNullOrEmpty(NexusAuthenticator.ApiKey?.key)) return null;
            Task<JObject?> requestTask = InFlightDetailsRequests.GetOrAdd(cacheKey, _ => GetModDetailsInternalAsync(gameDomain, nexusId, cacheKey, cacheFilePath));
            try
            {
                return await requestTask;
            }
            finally
            {
                InFlightDetailsRequests.TryRemove(cacheKey, out _);
            }
        }

        private static async Task<JObject?> GetModDetailsInternalAsync(string gameDomain, string nexusId, string cacheKey, string? cacheFilePath)
        {
            string requestUrl = BuildModDetailsEndpointUrl(gameDomain, nexusId);
            using HttpResponseMessage? responseMessage = await SendApiRequestAsync(HttpMethod.Get, requestUrl);
            if (responseMessage != null && responseMessage.IsSuccessStatusCode)
            {
                JObject details = JObject.Parse(await responseMessage.Content.ReadAsStringAsync());
                CacheModDetails(gameDomain, nexusId, details);
                return details;
            }

            if (!string.IsNullOrEmpty(cacheFilePath) && File.Exists(cacheFilePath))
            {
                try
                {
                    JObject fallbackDetails = JObject.Parse(await File.ReadAllTextAsync(cacheFilePath));
                    ModDetailsMemoryCache[cacheKey] = fallbackDetails;
                    return fallbackDetails;
                }
                catch (Exception exception)
                {
                    Logger.Exception(exception);
                }
            }

            return null;
        }

        public static async Task<string?> DownloadFileAsync(string downloadUrl, string destinationDirectory, string fallbackModName, IProgress<double>? progress = null)
        {
            if (string.IsNullOrEmpty(downloadUrl) || string.IsNullOrEmpty(destinationDirectory)) return null;
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                Logger.Log($"Downloading File:" + $"\n  Mod:       [{fallbackModName}]" + $"\n  Directory: [{destinationDirectory}]", false);

                using HttpResponseMessage responseMessage = await SharedHttpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
                if (!responseMessage.IsSuccessStatusCode) 
                    return null;

                string fileName = responseMessage.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? string.Empty;
                if (string.IsNullOrEmpty(fileName))
                {
                    string baseName = Path.GetFileNameWithoutExtension(fallbackModName);
                    if (string.IsNullOrEmpty(baseName)) baseName = FallbackDownloadFileName;
                    fileName = $"{baseName}{DefaultArchiveExtension}";
                }

                string? mediaType = responseMessage.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrEmpty(mediaType))
                {
                    string extension = mediaType.ToLowerInvariant() switch
                    {
                        "application/x-rar-compressed" or "application/vnd.rar" => ".rar",
                        "application/x-7z-compressed" => ".7z",
                        "application/zip" or "application/x-zip-compressed" => DefaultArchiveExtension,
                        _ => string.Empty
                    };

                    if (!string.IsNullOrEmpty(extension))
                        fileName = Path.ChangeExtension(fileName, extension);
                }

                if (!Directory.Exists(destinationDirectory))
                    Directory.CreateDirectory(destinationDirectory);

                string destinationPath = Path.Combine(destinationDirectory, fileName);
                await using Stream contentStream = await responseMessage.Content.ReadAsStreamAsync();
                await using FileStream fileStream = new(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 8192, useAsync: true);

                byte[] buffer = new byte[81920];
                long totalBytesRead = 0;
                long totalContentLength = responseMessage.Content.Headers.ContentLength ?? 0;
                int lastReportedPercent = -1;
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                    totalBytesRead += bytesRead;

                    if (totalContentLength > 0 && progress != null)
                    {
                        int currentPercent = (int)((double)totalBytesRead / totalContentLength * 100);
                        if (currentPercent > lastReportedPercent)
                        {
                            lastReportedPercent = currentPercent;
                            progress.Report(currentPercent);
                        }
                    }
                }

                stopwatch.Stop();
                Logger.Log($"Downloaded in {stopwatch.Elapsed.TotalMilliseconds:0}ms", false);

                progress?.Report(100);
                return destinationPath;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return null;
            }
        }

        #endregion

        #region Requirements & Browse Queries

        public static async Task<List<string>> GetRequirementIdsAsync(string gameDomain, string nexusId)
        {
            List<RequirementNode> requirementNodes = await GetModRequirementsAsync(gameDomain, nexusId);
            return requirementNodes.Where(node => !node.IsOptional && !node.IsExternal && !string.IsNullOrEmpty(node.NexusId)).Select(node => node.NexusId).Distinct().ToList();
        }

        public static async Task<List<RequirementNode>> GetModRequirementsAsync(string gameDomain, string nexusId)
        {
            List<RequirementNode> requirements = new();
            if (string.IsNullOrEmpty(gameDomain) || !int.TryParse(nexusId, out int parsedModId)) 
                return requirements;

            string graphQlQuery = @"
                query ModRequirementsQuery($ids: [CompositeDomainWithIdInput!]!) {
                    legacyModsByDomain(ids: $ids) {
                        nodes {
                            modId
                            name
                            modRequirements {
                                nexusRequirements {
                                    nodes {
                                        id
                                        modId
                                        modName
                                        notes
                                        url
                                        externalRequirement
                                    }
                                }
                            }
                        }
                    }
                }";

            object queryVariables = new
            {
                ids = new[]
                {
                    new
                    {
                        gameDomain,
                        modId = parsedModId
                    }
                }
            };

            JObject? response = await QueryGraphQlAsync(graphQlQuery, queryVariables);
            JArray? requirementNodesArray = response?.SelectToken(RequirementNodesPath) as JArray;
            if (requirementNodesArray == null) return requirements;

            HashSet<string> seenRequirementKeys = new();
            for (int nodeIndex = 0; nodeIndex < requirementNodesArray.Count; nodeIndex++)
            {
                if (requirementNodesArray[nodeIndex] is not JObject requirementObject)
                    continue;
                
                bool isExternal = requirementObject[ExternalRequirementFieldName]?.ToObject<bool>() ?? false;
                string requirementModId = requirementObject[ModIdFieldName]?.ToString() ?? string.Empty;
                string requirementUrl = requirementObject[UrlFieldName]?.ToString() ?? string.Empty;

                if (isExternal && TryParseNexusUrl(requirementUrl, gameDomain, out _, out string parsedRequirementId))
                {
                    requirementModId = parsedRequirementId;
                    isExternal = false;
                }

                if (!isExternal && (string.IsNullOrEmpty(requirementModId) || string.Equals(requirementModId, nexusId, StringComparison.OrdinalIgnoreCase))) 
                    continue;

                string uniqueKey = !string.IsNullOrEmpty(requirementModId) ? requirementModId : requirementUrl;
                if (string.IsNullOrEmpty(uniqueKey) || !seenRequirementKeys.Add(uniqueKey)) continue;

                string notes = TrimNexusFormatting(requirementObject[NotesFieldName]?.ToString() ?? string.Empty);
                bool isOptional = isExternal || IsNoteOptional(notes);
                requirements.Add(new RequirementNode
                {
                    NexusId = requirementModId,
                    ModName = requirementObject[ModNameFieldName]?.ToString() ?? $"Mod #{requirementModId}",
                    Notes = notes,
                    Url = requirementUrl,
                    IsExternal = isExternal,
                    IsOptional = isOptional,
                    IsSelected = !isOptional
                });
            }

            if (requirements.Count > 0)
            {
                Logger.Log($"Fetched Requirements:" + 
                           $"\n  Mod ID:   [{nexusId}]" + 
                           $"\n  Total:    [{requirements.Count}]" + 
                           $"\n  Required: [{requirements.Count(requirement => requirement.IsSelected)}]", false);
            }
            
            return requirements;
        }

        private static bool IsNoteOptional(string notes)
        {
            if (string.IsNullOrWhiteSpace(notes)) return false;
            return notes.Contains("optional", StringComparison.OrdinalIgnoreCase) || notes.Contains("not required", StringComparison.OrdinalIgnoreCase) || notes.Contains("recommended", StringComparison.OrdinalIgnoreCase) || notes.Contains("only needed if", StringComparison.OrdinalIgnoreCase) || notes.Contains("only if", StringComparison.OrdinalIgnoreCase);
        }

        public static async Task<List<JObject>> GetTrendingAsync(string gameDomain, IEnumerable<string>? excludedTags = null) => await GetBrowseModsAsync(gameDomain, CategoryTrending, PeriodSevenDays, string.Empty, excludedTags, includedTags: null, count: 6);

        public static async Task<List<JObject>> GetBrowseModsAsync(string gameDomain, string category, string period, string searchQuery, IEnumerable<string>? excludedTags = null, IEnumerable<string>? includedTags = null, int count = 24, int offset = 0)
        {
            const string browseModsQuery = @"
                query ModsListing($count: Int, $offset: Int, $filter: ModsFilter, $postFilter: ModsFilter, $sort: [ModsSort!]) {
                    mods(count: $count, offset: $offset, filter: $filter, postFilter: $postFilter, sort: $sort, viewUserBlockedContent: false) {
                        nodesCount
                        nodes {
                            modId
                            name
                            summary
                            thumbnailUrl
                            pictureUrl
                            version
                            downloads
                            endorsements
                            fileSize
                            createdAt
                            updatedAt
                            game {
                                domainName
                                name
                            }
                            modCategory {
                                categoryId
                                name
                            }
                            uploader {
                                name
                                avatar
                            }
                        }
                    }
                }";

            Dictionary<string, object> filterDictionary = new()
            {
                ["gameDomainName"] = new[]
                {
                    new
                    {
                        op = "EQUALS",
                        value = gameDomain
                    }
                }
            };

            if (!string.IsNullOrWhiteSpace(searchQuery))
                filterDictionary[OutputNameKey] = new[]
                {
                    new
                    {
                        op = "WILDCARD",
                        value = searchQuery.Trim()
                    }
                };

            if (category == CategoryUpdated)
                filterDictionary["hasUpdated"] = new[]
                {
                    new
                    {
                        op = "EQUALS",
                        value = true
                    }
                };

            string effectivePeriod = category == CategoryTrending && period == PeriodAllTime ? PeriodSevenDays : period;
            long? minCreatedTimestamp = GetPeriodTimestamp(effectivePeriod);
            if (minCreatedTimestamp.HasValue && category is CategoryPopular or CategoryTrending or CategoryNew)
                filterDictionary[CreatedAtFieldName] = new[]
                {
                    new
                    {
                        op = "GTE",
                        value = minCreatedTimestamp.Value.ToString()
                    }
                };

            List<object> tagFilters = new();
            List<string>? includeList = includedTags?.Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct().ToList();

            if (includeList != null)
                for (int tagIndex = 0; tagIndex < includeList.Count; tagIndex++)
                {
                    tagFilters.Add(new
                    {
                        op = "EQUALS",
                        value = includeList[tagIndex]
                    });
                }

            List<string>? excludeList = excludedTags?.Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct().ToList();
            List<object> excludeTagFilters = new();
            if (excludeList != null)
            {
                for (int tagIndex = 0; tagIndex < excludeList.Count; tagIndex++)
                {
                    object excludeRule = new
                    {
                        op = "NOT_EQUALS",
                        value = excludeList[tagIndex]
                    };
                    tagFilters.Add(excludeRule);
                    excludeTagFilters.Add(excludeRule);
                }
            }

            if (tagFilters.Count > 0) 
                filterDictionary["tag"] = tagFilters.ToArray();

            Dictionary<string, object> postFilterDictionary = new();
            if (excludeTagFilters.Count > 0) postFilterDictionary["tag"] = excludeTagFilters.ToArray();
            object queryVariables = new
            {
                count,
                offset = category == CategorySurprise ? Random.Shared.Next(0, 150) : offset,
                filter = filterDictionary,
                postFilter = postFilterDictionary,
                sort = GetSortForCategory(category)
            };

            JObject? response = await QueryGraphQlAsync(browseModsQuery, queryVariables);
            JArray? modNodesArray = response?.SelectToken(BrowseModNodesPath) as JArray;
            if (modNodesArray == null) return new List<JObject>();
            
            List<JObject> normalizedMods = new(modNodesArray.Count);
            for (int modIndex = 0; modIndex < modNodesArray.Count; modIndex++)
            {
                if (modNodesArray[modIndex] is JObject modNode) 
                    normalizedMods.Add(NormalizeModJObject(modNode, gameDomain));
            }

            Logger.Log($"Fetched Browse Data" + 
                       $"\n  Game:     [{gameDomain}]" + 
                       $"\n  Category: [{category}]" + 
                       $"\n  Returned: [{normalizedMods.Count}]", false);
            return category == CategorySurprise ? normalizedMods.OrderBy(_ => Random.Shared.Next()).ToList() : normalizedMods;
        }

        private static object[] GetSortForCategory(string category)
        {
            return category switch
            {
                CategoryUpdated => new object[]
                {
                    new
                    {
                        updatedAt = new
                        {
                            direction = "DESC"
                        }
                    }
                },
                CategoryTrending => new object[]
                {
                    new
                    {
                        endorsements = new
                        {
                            direction = "DESC"
                        }
                    }
                },
                CategoryPopular => new object[]
                {
                    new
                    {
                        downloads = new
                        {
                            direction = "DESC"
                        }
                    }
                },
                _ => new object[]
                {
                    new
                    {
                        createdAt = new
                        {
                            direction = "DESC"
                        }
                    }
                }
            };
        }

        private static long? GetPeriodTimestamp(string period)
        {
            DateTimeOffset utcNow = DateTimeOffset.UtcNow;
            return period switch
            {
                PeriodTwentyFourHours => utcNow.AddDays(-1).ToUnixTimeSeconds(),
                PeriodSevenDays => utcNow.AddDays(-7).ToUnixTimeSeconds(),
                PeriodFourteenDays => utcNow.AddDays(-14).ToUnixTimeSeconds(),
                PeriodThirtyDays => utcNow.AddDays(-30).ToUnixTimeSeconds(),
                PeriodOneYear => utcNow.AddYears(-1).ToUnixTimeSeconds(),
                _ => null
            };
        }

        private static JObject NormalizeModJObject(JObject modNode, string gameDomain)
        {
            JObject? gameObject = modNode[GameObjectFieldName] as JObject;
            JObject? uploaderObject = modNode[UploaderObjectFieldName] as JObject;
            JObject? categoryObject = modNode[ModCategoryObjectFieldName] as JObject;
            return new JObject
            {
                [OutputModIdKey] = modNode[ModIdFieldName]?.ToString() ?? string.Empty,
                [OutputDomainNameKey] = gameObject?[DomainNameFieldName]?.ToString() ?? gameDomain,
                [OutputGameNameKey] = gameObject?[NameFieldName]?.ToString() ?? string.Empty,
                [OutputNameKey] = modNode[NameFieldName]?.ToString() ?? string.Empty,
                [OutputSummaryKey] = modNode["summary"]?.ToString() ?? string.Empty,
                [OutputPictureUrlKey] = modNode[PictureUrlFieldName]?.ToString() ?? modNode[ThumbnailUrlFieldName]?.ToString() ?? string.Empty,
                [OutputVersionKey] = modNode[VersionFieldName]?.ToString() ?? string.Empty,
                [OutputAuthorKey] = uploaderObject?[NameFieldName]?.ToString() ?? "Unknown",
                [OutputAuthorAvatarKey] = uploaderObject?[AvatarFieldName]?.ToString() ?? string.Empty,
                [OutputCategoryNameKey] = categoryObject?[NameFieldName]?.ToString() ?? "Mod",
                [OutputEndorsementCountKey] = modNode[EndorsementsFieldName]?.ToObject<long>() ?? 0,
                [OutputModDownloadsKey] = modNode[DownloadsFieldName]?.ToObject<long>() ?? 0,
                [OutputFileSizeKey] = modNode[FileSizeFieldName]?.ToObject<long>() ?? 0,
                [OutputCreatedTimeKey] = modNode[CreatedAtFieldName]?.ToString() ?? string.Empty,
                [OutputUpdatedTimeKey] = modNode[UpdatedAtFieldName]?.ToString() ?? string.Empty
            };
        }

        #endregion

        #region Formatting Helpers

        public static string FormatNexusDate(JToken? timestampToken, JToken? timeStringToken)
        {
            if (long.TryParse(timestampToken?.ToString(), out long unixSeconds) && unixSeconds > 0) 
                return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime.ToString("dd MMM yyyy");

            if (DateTimeOffset.TryParse(timeStringToken?.ToString(), out DateTimeOffset parsedDate)) 
                return parsedDate.LocalDateTime.ToString("dd MMM yyyy");

            return "-";
        }

        public static string FormatRelativeTime(JToken? timestampToken, JToken? timeStringToken)
        {
            DateTimeOffset targetTime = DateTimeOffset.MinValue;
            if (long.TryParse(timestampToken?.ToString(), out long unixSeconds) && unixSeconds > 0) 
                targetTime = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            
            else if (DateTimeOffset.TryParse(timeStringToken?.ToString(), out DateTimeOffset parsedDate)) 
                targetTime = parsedDate;

            if (targetTime == DateTimeOffset.MinValue) 
                return "-";

            TimeSpan elapsed = DateTimeOffset.UtcNow - targetTime;
            if (elapsed.TotalMinutes < 1) return "Just now";
            if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes}m ago";
            if (elapsed.TotalHours < 24) return $"{(int)elapsed.TotalHours}h ago";
            if (elapsed.TotalDays < 30) return $"{(int)elapsed.TotalDays}d ago";
            if (elapsed.TotalDays < 365) return $"{(int)(elapsed.TotalDays / 30)}mo ago";
            return $"{(int)(elapsed.TotalDays / 365)}y ago";
        }

        public static string FormatCompactNumber(long number)
        {
            if (number >= 1_000_000) return $"{number / 1_000_000D:0.#}M";
            if (number >= 1_000) return $"{number / 1_000D:0.#}k";
            return number.ToString();
        }

        public static string FormatFileSize(long sizeInKbOrBytes)
        {
            if (sizeInKbOrBytes <= 0) return "-";
            double kilobytes = sizeInKbOrBytes > 10_000_000 ? sizeInKbOrBytes / 1024D : sizeInKbOrBytes;
            if (kilobytes >= 1024 * 1024) return $"{kilobytes / (1024D * 1024D):0.0}GB";
            if (kilobytes >= 1024) return $"{kilobytes / 1024D:0.0}MB";
            return $"{kilobytes:0.0}KB";
        }

        public static string TryCleanVersion(string version)
        {
            if (string.IsNullOrEmpty(version)) 
                return string.Empty;

            List<string> cleanParts = new();
            string[] versionSegments = version.Split('.');
            for (int segmentIndex = 0; segmentIndex < versionSegments.Length; segmentIndex++)
            {
                string segment = versionSegments[segmentIndex];
                if (segment.Length >= 5 && int.TryParse(segment, out _)) break;

                cleanParts.Add(segment);
                if (cleanParts.Count >= 4) break;
            }

            return string.Join(".", cleanParts);
        }

        public static string TrimNexusFormatting(string input) => WebUtility.HtmlDecode(input).Trim();

        #endregion
    }
}