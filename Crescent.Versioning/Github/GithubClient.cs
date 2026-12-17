using Newtonsoft.Json.Linq;
using Silk.Utilities;

namespace Crescent.Versioning
{
    public class GithubClient
    {
        public const string Owner = "Silk15";
        public const string Repository = "Crescent-Mod-Manager";
        public const string TagNameFieldName = "tag_name";
        public const string NameFieldName = "name";
        public const string BodyFieldName = "body";
        public const string AssetsFieldName = "assets";
        public const string BrowserDownloadUrlFieldName = "browser_download_url";
        public const string SizeFieldName = "size";
        public const string ArchiveExtension = ".zip";
        public const string DefaultAssetName = "Crescent.zip";
        public const string NoChangelog = "No Changelog Found";

        #region URL Builders & HTTP Client

        public static string BuildLatestReleaseUrl(string owner = Owner, string repository = Repository) => $"https://api.github.com/repos/{owner}/{repository}/releases/latest";

        public static HttpClient CreateHttpClient()
        {
            HttpClient httpClient = new();
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(Repository);
            httpClient.Timeout = TimeSpan.FromMinutes(10);
            return httpClient;
        }

        #endregion

        #region Release Retrieval & Download

        public static async Task<Version?> GetLatestReleaseAsync()
        {
            try
            {
                using HttpClient httpClient = CreateHttpClient();
                string releaseEndpointUrl = BuildLatestReleaseUrl();
                string releaseJson = await httpClient.GetStringAsync(releaseEndpointUrl);
                JObject releaseObject = JObject.Parse(releaseJson);

                string? tagName = releaseObject[TagNameFieldName]?.ToString();
                if (string.IsNullOrEmpty(tagName)) return null;

                string releaseTitle = releaseObject[NameFieldName]?.ToString() ?? $"Crescent {tagName}";
                string releaseNotes = releaseObject[BodyFieldName]?.ToString() ?? NoChangelog;

                JArray? releaseAssets = releaseObject[AssetsFieldName] as JArray;
                if (releaseAssets == null || releaseAssets.Count == 0) return null;
                JToken? matchedAsset = releaseAssets.FirstOrDefault(asset => asset[NameFieldName]?.ToString()?.EndsWith(ArchiveExtension, StringComparison.OrdinalIgnoreCase) == true) ?? releaseAssets[0];

                string assetName = matchedAsset[NameFieldName]?.ToString() ?? DefaultAssetName;
                string downloadUrl = matchedAsset[BrowserDownloadUrlFieldName]?.ToString() ?? string.Empty;
                long sizeBytes = matchedAsset[SizeFieldName]?.ToObject<long>() ?? 0;

                if (string.IsNullOrEmpty(downloadUrl)) return null;
                return new Version
                {
                    name = releaseTitle,
                    version = tagName,
                    assetName = assetName,
                    downloadUrl = downloadUrl,
                    releaseNotes = releaseNotes,
                    sizeBytes = sizeBytes
                };
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return null;
            }
        }

        public static async Task<bool> DownloadFileAsync(string downloadUrl, string destinationFilePath, Action<long, long>? onProgress = null)
        {
            try
            {
                string? parentDirectory = Path.GetDirectoryName(destinationFilePath);
                if (!string.IsNullOrEmpty(parentDirectory) && !Directory.Exists(parentDirectory))
                    Directory.CreateDirectory(parentDirectory);

                using HttpClient httpClient = CreateHttpClient();
                using HttpResponseMessage responseMessage = await httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);

                responseMessage.EnsureSuccessStatusCode();
                long totalBytes = responseMessage.Content.Headers.ContentLength ?? 0;
                long downloadedBytes = 0;
                byte[] buffer = new byte[81920];

                await using Stream contentStream = await responseMessage.Content.ReadAsStreamAsync();
                await using FileStream fileStream = new(destinationFilePath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 8192, useAsync: true);

                int bytesRead;
                DateTime lastReportTimeUtc = DateTime.MinValue;
                while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    await fileStream.WriteAsync(buffer, 0, bytesRead);
                    downloadedBytes += bytesRead;

                    if (onProgress != null && (DateTime.UtcNow - lastReportTimeUtc).TotalMilliseconds >= 80)
                    {
                        lastReportTimeUtc = DateTime.UtcNow;
                        onProgress.Invoke(downloadedBytes, totalBytes);
                    }
                }

                onProgress?.Invoke(downloadedBytes, totalBytes);
                return true;
            }
            catch (Exception exception)
            {
                Logger.Exception(exception);
                return false;
            }
        }

        #endregion
    }
}