using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;

namespace NzbDrone.Core.Download.Clients.Transmission
{
    public interface ITransmissionProxy
    {
        Task<IReadOnlyCollection<TransmissionTorrent>> GetTorrents(IReadOnlyCollection<string> hashStrings, TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentFromUrl(string torrentUrl, string downloadDirectory, TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentFromData(byte[] torrentData, string downloadDirectory, TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task<TransmissionConfig> GetConfig(TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task<string> GetProtocolVersion(TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task<string> GetClientVersion(TransmissionSettings settings, bool force = false, CancellationToken cancellationToken = default);
        Task RemoveTorrent(string hash, bool removeData, TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task MoveTorrentToTopInQueue(string hashString, TransmissionSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentLabels(string hash, IEnumerable<string> labels, TransmissionSettings settings, CancellationToken cancellationToken = default);
    }

    public class TransmissionProxy : ITransmissionProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        private readonly ICached<string> _authSessionIdCache;
        private readonly ICached<string> _versionCache;

        public TransmissionProxy(ICacheManager cacheManager, IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _authSessionIdCache = cacheManager.GetCache<string>(GetType(), "authSessionID");
            _versionCache = cacheManager.GetCache<string>(GetType(), "versions");
        }

        public async Task<IReadOnlyCollection<TransmissionTorrent>> GetTorrents(IReadOnlyCollection<string> hashStrings, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var result = await GetTorrentStatus(hashStrings, settings, cancellationToken);

            var torrents = ((JArray)result.Arguments["torrents"]).ToObject<ReadOnlyCollection<TransmissionTorrent>>();

            return torrents;
        }

        public async Task AddTorrentFromUrl(string torrentUrl, string downloadDirectory, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var arguments = new Dictionary<string, object>
            {
                { "filename", torrentUrl },
                { "paused", settings.AddPaused }
            };

            if (!downloadDirectory.IsNullOrWhiteSpace())
            {
                arguments.Add("download-dir", downloadDirectory);
            }

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                arguments.Add("labels", new List<string> { settings.TvCategory });
            }

            await ProcessRequest("torrent-add", arguments, settings, cancellationToken);
        }

        public async Task AddTorrentFromData(byte[] torrentData, string downloadDirectory, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var arguments = new Dictionary<string, object>
            {
                { "metainfo", Convert.ToBase64String(torrentData) },
                { "paused", settings.AddPaused }
            };

            if (!downloadDirectory.IsNullOrWhiteSpace())
            {
                arguments.Add("download-dir", downloadDirectory);
            }

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                arguments.Add("labels", new List<string> { settings.TvCategory });
            }

            await ProcessRequest("torrent-add", arguments, settings, cancellationToken);
        }

        public async Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            if (seedConfiguration == null)
            {
                return;
            }

            var arguments = new Dictionary<string, object>
            {
                { "ids", new List<string> { hash } }
            };

            if (seedConfiguration.Ratio != null)
            {
                arguments.Add("seedRatioLimit", seedConfiguration.Ratio.Value);
                arguments.Add("seedRatioMode", 1);
            }

            if (seedConfiguration.SeedTime != null)
            {
                arguments.Add("seedIdleLimit", Convert.ToInt32(seedConfiguration.SeedTime.Value.TotalMinutes));
                arguments.Add("seedIdleMode", 1);
            }

            // Avoid extraneous request if no limits are to be set
            if (arguments.All(arg => arg.Key == "ids"))
            {
                return;
            }

            await ProcessRequest("torrent-set", arguments, settings, cancellationToken);
        }

        public async Task<string> GetProtocolVersion(TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var config = await GetConfig(settings, cancellationToken);

            return config.RpcVersion;
        }

        public async Task<string> GetClientVersion(TransmissionSettings settings, bool force = false, CancellationToken cancellationToken = default)
        {
            var cacheKey = $"version:{$"{GetBaseUrl(settings)}:{settings.Password}".SHA256Hash()}";

            if (force)
            {
                _versionCache.Remove(cacheKey);
            }

            return await _versionCache.GetAsync(cacheKey, async token => (await GetConfig(settings, token)).Version, TimeSpan.FromHours(6), cancellationToken);
        }

        public async Task<TransmissionConfig> GetConfig(TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            // Gets the transmission version.
            var result = await GetSessionVariables(settings, cancellationToken);

            return Json.Deserialize<TransmissionConfig>(result.Arguments.ToJson());
        }

        public async Task RemoveTorrent(string hashString, bool removeData, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var arguments = new Dictionary<string, object>
            {
                { "ids", new List<string> { hashString } },
                { "delete-local-data", removeData }
            };

            await ProcessRequest("torrent-remove", arguments, settings, cancellationToken);
        }

        public async Task MoveTorrentToTopInQueue(string hashString, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var arguments = new Dictionary<string, object>
            {
                { "ids", new List<string> { hashString } }
            };

            await ProcessRequest("queue-move-top", arguments, settings, cancellationToken);
        }

        public async Task SetTorrentLabels(string hash, IEnumerable<string> labels, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var arguments = new Dictionary<string, object>
            {
                { "ids", new List<string> { hash } },
                { "labels", labels.ToImmutableHashSet() }
            };

            await ProcessRequest("torrent-set", arguments, settings, cancellationToken);
        }

        private async Task<TransmissionResponse> GetSessionVariables(TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            // Retrieve transmission information such as the default download directory, bandwidth throttling and seed ratio.

            return await ProcessRequest("session-get", null, settings, cancellationToken);
        }

        private async Task<TransmissionResponse> GetSessionStatistics(TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest("session-stats", null, settings, cancellationToken);
        }

        private async Task<TransmissionResponse> GetTorrentStatus(IEnumerable<string> hashStrings, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            var fields = new List<string>
            {
                "id",
                "hashString", // Unique torrent ID. Use this instead of the client id?
                "name",
                "downloadDir",
                "totalSize",
                "leftUntilDone",
                "isFinished",
                "eta",
                "status",
                "secondsDownloading",
                "secondsSeeding",
                "errorString",
                "uploadedEver",
                "downloadedEver",
                "seedRatioLimit",
                "seedRatioMode",
                "seedIdleLimit",
                "seedIdleMode",
                "fileCount",
                "file-count",
                "labels"
            };

            var arguments = new Dictionary<string, object>
            {
                { "fields", fields }
            };

            if (hashStrings != null)
            {
                arguments.Add("ids", hashStrings);
            }

            var result = await ProcessRequest("torrent-get", arguments, settings, cancellationToken);

            return result;
        }

        private string GetBaseUrl(TransmissionSettings settings)
        {
            return HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase);
        }

        private HttpRequestBuilder BuildRequest(TransmissionSettings settings)
        {
            var requestBuilder = new HttpRequestBuilder(GetBaseUrl(settings))
                .Resource("rpc")
                .Accept(HttpAccept.Json);

            requestBuilder.LogResponseContent = true;
            requestBuilder.NetworkCredential = new BasicNetworkCredential(settings.Username, settings.Password);
            requestBuilder.AllowAutoRedirect = false;

            return requestBuilder;
        }

        private async Task AuthenticateClient(HttpRequestBuilder requestBuilder, TransmissionSettings settings, bool reauthenticate = false, CancellationToken cancellationToken = default)
        {
            var authKey = $"{requestBuilder.BaseUrl}:{settings.Password}";

            var sessionId = _authSessionIdCache.Find(authKey);

            if (sessionId == null || reauthenticate)
            {
                _authSessionIdCache.Remove(authKey);

                var authLoginRequest = BuildRequest(settings).Build();
                authLoginRequest.SuppressHttpError = true;

                var response = await _httpClient.ExecuteAsync(authLoginRequest, cancellationToken);

                switch (response.StatusCode)
                {
                    case HttpStatusCode.MovedPermanently:
                        var url = response.Headers.GetSingleValue("Location");

                        throw new DownloadClientException("Remote site redirected to " + url);
                    case HttpStatusCode.Forbidden:
                        throw new DownloadClientException($"Failed to authenticate with Transmission. It may be necessary to add {BuildInfo.AppName}'s IP address to RPC whitelist.");
                    case HttpStatusCode.Conflict:
                        sessionId = response.Headers.GetSingleValue("X-Transmission-Session-Id");

                        if (sessionId == null)
                        {
                            throw new DownloadClientException("Remote host did not return a Session Id.");
                        }

                        break;
                    default:
                        throw new DownloadClientAuthenticationException("Failed to authenticate with Transmission.");
                }

                _logger.Debug("Transmission authentication succeeded.");

                _authSessionIdCache.Set(authKey, sessionId);
            }

            requestBuilder.SetHeader("X-Transmission-Session-Id", sessionId);
        }

        public async Task<TransmissionResponse> ProcessRequest(string action, object arguments, TransmissionSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                var requestBuilder = BuildRequest(settings);
                requestBuilder.Headers.ContentType = "application/json";
                requestBuilder.SuppressHttpError = true;

                await AuthenticateClient(requestBuilder, settings, cancellationToken: cancellationToken);

                var request = requestBuilder.Post().Build();

                var data = new Dictionary<string, object>();
                data.Add("method", action);

                if (arguments != null)
                {
                    data.Add("arguments", arguments);
                }

                request.SetContent(data.ToJson());
                request.ContentSummary = string.Format("{0}(...)", action);

                var response = await _httpClient.ExecuteAsync(request, cancellationToken);

                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    await AuthenticateClient(requestBuilder, settings, true, cancellationToken);

                    request = requestBuilder.Post().Build();

                    request.SetContent(data.ToJson());
                    request.ContentSummary = string.Format("{0}(...)", action);

                    response = await _httpClient.ExecuteAsync(request, cancellationToken);
                }
                else if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new DownloadClientAuthenticationException("User authentication failed.");
                }

                var transmissionResponse = Json.Deserialize<TransmissionResponse>(response.Content);

                if (transmissionResponse == null)
                {
                    throw new TransmissionException("Unexpected response");
                }
                else if (transmissionResponse.Result != "success")
                {
                    throw new TransmissionException(transmissionResponse.Result);
                }

                return transmissionResponse;
            }
            catch (HttpException ex)
            {
                throw new DownloadClientException("Unable to connect to Transmission, please check your settings", ex);
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to Transmission, certificate validation failed.", ex);
                }

                throw new DownloadClientUnavailableException("Unable to connect to Transmission, please check your settings", ex);
            }
        }
    }
}
