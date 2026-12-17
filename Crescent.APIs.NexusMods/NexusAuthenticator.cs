using Newtonsoft.Json.Linq;
using Silk.Utilities;

namespace Crescent.APIs.NexusMods
{
    public static class NexusAuthenticator
    {
        public const string ValidateUserEndpointUrl = "https://api.nexusmods.com/v1/users/validate.json";
        public const string ApiKeyHeaderName = "apikey";
        public const string UserAgentHeaderName = "User-Agent";
        public const string ProfileUrlFieldName = "profile_url";
        public const string ApiFileName = "nexus.api";

        public static readonly string ApiFilePath = Path.Combine(Runtime.DataPath, ApiFileName);
        public static readonly string AgentValue = $"CrescentModManager/{Runtime.Current.Version}";

        public static byte[]? UserAvatarBytes { get; private set; }
        public static JObject? UserProfile { get; private set; }
        public static ApiKey? ApiKey { get; private set; }

        #region Initialization

        [InitialiseOnLoad]
        public static void Initialise()
        {
            ApiStartupProcess.onStartupTasksGathered += () => new IStartupTask[]
            {
                new LoadApiKeyTask(),
                new SignInTask()
            };
        }

        #endregion

        #region Startup Tasks

        public class LoadApiKeyTask : IStartupTask
        {
            public string GetName() => GetType().FullName!;

            public async Task ExecuteAsync(Action<string>? updateTask)
            {
                updateTask?.Invoke("Loading Nexus API Key...");
                if (File.Exists(ApiFilePath)) ApiKey = await FileManager.ReadJsonAsync<ApiKey>(ApiFilePath);
                else
                {
                    ApiKey = new ApiKey();
                    await FileManager.WriteJsonAsync(ApiFilePath, ApiKey);
                }
            }
        }

        public class SignInTask : IStartupTask
        {
            public string GetName() => GetType().FullName!;

            public async Task ExecuteAsync(Action<string>? updateTask)
            {
                updateTask?.Invoke("Signing In to Nexus Mods API...");
                if (ApiKey == null || string.IsNullOrEmpty(ApiKey.key)) return;
                try
                {
                    using HttpClient httpClient = new();
                    using HttpRequestMessage requestMessage = new(HttpMethod.Get, ValidateUserEndpointUrl);
                    requestMessage.Headers.Add(ApiKeyHeaderName, ApiKey.key);
                    requestMessage.Headers.Add(UserAgentHeaderName, AgentValue);

                    using HttpResponseMessage responseMessage = await httpClient.SendAsync(requestMessage);
                    if (responseMessage.IsSuccessStatusCode)
                    {
                        string responseJson = await responseMessage.Content.ReadAsStringAsync();
                        UserProfile = JObject.Parse(responseJson);

                        string profileUrl = UserProfile[ProfileUrlFieldName]?.ToString() ?? string.Empty;
                        if (!string.IsNullOrEmpty(profileUrl)) UserAvatarBytes = await httpClient.GetByteArrayAsync(profileUrl);
                    }
                    else
                    {
                        ApiKey.key = string.Empty;
                        UserProfile = null;
                        UserAvatarBytes = null;
                        await FileManager.WriteJsonAsync(ApiFilePath, ApiKey);
                    }
                }
                catch (Exception exception)
                {
                    Logger.Exception(exception);
                }
            }
        }

        #endregion
    }
}