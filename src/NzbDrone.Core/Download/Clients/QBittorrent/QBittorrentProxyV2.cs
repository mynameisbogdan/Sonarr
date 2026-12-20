using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;

namespace NzbDrone.Core.Download.Clients.QBittorrent
{
    // API https://github.com/qbittorrent/qBittorrent/wiki/Web-API-Documentation

    public class QBittorrentProxyV2 : IQBittorrentProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;
        private readonly ICached<Dictionary<string, string>> _authCookieCache;

        public QBittorrentProxyV2(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _authCookieCache = cacheManager.GetCache<Dictionary<string, string>>(GetType(), "authCookies");
        }

        public async Task<bool> IsApiSupported(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            // We can do the api test without having to authenticate since v3.2.0-v4.0.4 will return 404 on the request.
            var request = BuildRequest(settings).Resource("/api/v2/app/webapiVersion");
            request.SuppressHttpError = true;

            try
            {
                var response = await _httpClient.ExecuteAsync(request.Build(), cancellationToken);

                // Version request will return 404 if it doesn't exist.
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return false;
                }

                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    return true;
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new DownloadClientException("Failed to connect to qBittorrent. Check your settings and qBittorrent configuration.", new HttpException(response));
                }

                if (response.HasHttpError)
                {
                    throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", new HttpException(response));
                }

                return true;
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to qBittorrent, certificate validation failed.", ex);
                }

                throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", ex);
            }
        }

        public async Task<Version> GetApiVersion(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/app/webapiVersion");
            var response = Version.Parse(await ProcessRequest(request, settings, cancellationToken));

            return response;
        }

        public async Task<string> GetVersion(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/app/version");
            var response = (await ProcessRequest(request, settings, cancellationToken)).TrimStart('v');

            // eg "4.2alpha"
            return response;
        }

        public async Task<QBittorrentPreferences> GetConfig(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/app/preferences");
            var response = await ProcessRequest<QBittorrentPreferences>(request, settings, cancellationToken);

            return response;
        }

        public async Task<List<QBittorrentTorrent>> GetTorrents(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/info");
            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddQueryParam("category", settings.TvCategory);
            }

            var response = await ProcessRequest<List<QBittorrentTorrent>>(request, settings, cancellationToken);

            return response;
        }

        public async Task<bool> IsTorrentLoaded(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/properties")
                                                .AddQueryParam("hash", hash);
            request.LogHttpError = false;

            try
            {
                await ProcessRequest(request, settings, cancellationToken);

                return true;
            }
            catch
            {
                return false;
            }
        }

        public async Task<QBittorrentTorrentProperties> GetTorrentProperties(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/properties")
                                                .AddQueryParam("hash", hash);
            var response = await ProcessRequest<QBittorrentTorrentProperties>(request, settings, cancellationToken);

            return response;
        }

        public async Task<List<QBittorrentTorrentFile>> GetTorrentFiles(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/files")
                                                .AddQueryParam("hash", hash);
            var response = await ProcessRequest<List<QBittorrentTorrentFile>>(request, settings, cancellationToken);

            return response;
        }

        public async Task AddTorrentFromUrl(string torrentUrl, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/add")
                                                .Post()
                                                .AddFormParameter("urls", torrentUrl);

            await AddTorrentDownloadFormParameters(request, settings, cancellationToken);

            if (seedConfiguration != null)
            {
                await AddTorrentSeedingFormParameters(request, seedConfiguration, settings, cancellationToken: cancellationToken);
            }

            var result = await ProcessRequest(request, settings, cancellationToken);

            // Note: Older qbit versions returned nothing, so we can't do != "Ok." here.
            if (result == "Fails.")
            {
                throw new DownloadClientException("Download client failed to add torrent by url");
            }
        }

        public async Task AddTorrentFromFile(string fileName, byte[] fileContent, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/add")
                                                .Post()
                                                .AddFormUpload("torrents", fileName, fileContent);

            await AddTorrentDownloadFormParameters(request, settings, cancellationToken);

            if (seedConfiguration != null)
            {
                await AddTorrentSeedingFormParameters(request, seedConfiguration, settings, cancellationToken: cancellationToken);
            }

            var result = await ProcessRequest(request, settings, cancellationToken);

            // Note: Current qbit versions return nothing, so we can't do != "Ok." here.
            if (result == "Fails.")
            {
                throw new DownloadClientException("Download client failed to add torrent");
            }
        }

        public async Task RemoveTorrent(string hash, bool removeData, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/delete")
                                                .Post()
                                                .AddFormParameter("hashes", hash);

            if (removeData)
            {
                request.AddFormParameter("deleteFiles", "true");
            }

            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task SetTorrentLabel(string hash, string label, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/setCategory")
                                                .Post()
                                                .AddFormParameter("hashes", hash)
                                                .AddFormParameter("category", label);
            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task AddLabel(string label, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/createCategory")
                                                .Post()
                                                .AddFormParameter("category", label);
            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task<Dictionary<string, QBittorrentLabel>> GetLabels(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/categories");
            return Json.Deserialize<Dictionary<string, QBittorrentLabel>>(await ProcessRequest(request, settings, cancellationToken));
        }

        private async Task AddTorrentSeedingFormParameters(HttpRequestBuilder request, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, bool always = false, CancellationToken cancellationToken = default)
        {
            var ratioLimit = seedConfiguration.Ratio ?? -2;
            var seedingTimeLimit = seedConfiguration.SeedTime.HasValue ? (long)seedConfiguration.SeedTime.Value.TotalMinutes : -2;

            if (ratioLimit != -2 || always)
            {
                request.AddFormParameter("ratioLimit", ratioLimit);
            }

            if (seedingTimeLimit != -2 || always)
            {
                request.AddFormParameter(await GetSeedingTimeLimitParameterName(settings, cancellationToken), seedingTimeLimit);
            }

            if (seedConfiguration.DownloadSpeedLimit is > 0)
            {
                request.AddFormParameter("dlLimit", seedConfiguration.DownloadSpeedLimit.Value.Megabytes());
            }

            if (seedConfiguration.UploadSpeedLimit is > 0)
            {
                request.AddFormParameter("upLimit", seedConfiguration.UploadSpeedLimit.Value.Megabytes());
            }
        }

        private async Task<string> GetSeedingTimeLimitParameterName(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            if ((QBittorrentSeedTimeType)settings.SeedTimeType == QBittorrentSeedTimeType.Total)
            {
                return "seedingTimeLimit";
            }

            // inactiveSeedingTimeLimit was added in api v2.9.2 (qBittorrent 4.6.0)
            if (await GetApiVersion(settings, cancellationToken) >= new Version(2, 9, 2))
            {
                return "inactiveSeedingTimeLimit";
            }

            _logger.Warn("Inactive seed time requires qBittorrent 4.6.0 or later, sending seed time as total seeding time instead");

            return "seedingTimeLimit";
        }

        private async Task AddTorrentDownloadFormParameters(HttpRequestBuilder request, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddFormParameter("category", settings.TvCategory);
            }

            // Avoid extraneous API version check if initial state is ForceStart
            if ((QBittorrentState)settings.InitialState is QBittorrentState.Start or QBittorrentState.Stop)
            {
                var stoppedParameterName = await GetApiVersion(settings, cancellationToken) >= new Version(2, 11, 0) ? "stopped" : "paused";

                // Note: ForceStart is handled by separate api call
                if ((QBittorrentState)settings.InitialState == QBittorrentState.Start)
                {
                    request.AddFormParameter(stoppedParameterName, false);
                }
                else if ((QBittorrentState)settings.InitialState == QBittorrentState.Stop)
                {
                    request.AddFormParameter(stoppedParameterName, true);
                }
            }

            if (settings.SequentialOrder)
            {
                request.AddFormParameter("sequentialDownload", true);
            }

            if (settings.FirstAndLast)
            {
                request.AddFormParameter("firstLastPiecePrio", true);
            }

            if ((QBittorrentContentLayout)settings.ContentLayout == QBittorrentContentLayout.Original)
            {
                request.AddFormParameter("contentLayout", "Original");
            }
            else if ((QBittorrentContentLayout)settings.ContentLayout == QBittorrentContentLayout.Subfolder)
            {
                request.AddFormParameter("contentLayout", "Subfolder");
            }
        }

        public async Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/setShareLimits")
                                                .Post()
                                                .AddFormParameter("hashes", hash);

            await AddTorrentSeedingFormParameters(request, seedConfiguration, settings, true, cancellationToken);

            try
            {
                await ProcessRequest(request, settings, cancellationToken);
            }
            catch (DownloadClientException ex)
            {
                // setShareLimits was added in api v2.0.1 so catch it case of the unlikely event that someone has api v2.0
                if (ex.InnerException is HttpException httpException && httpException.Response.StatusCode == HttpStatusCode.NotFound)
                {
                    return;
                }

                throw;
            }
        }

        public async Task MoveTorrentToTopInQueue(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/topPrio")
                                                .Post()
                                                .AddFormParameter("hashes", hash);

            try
            {
                await ProcessRequest(request, settings, cancellationToken);
            }
            catch (DownloadClientException ex)
            {
                // qBittorrent rejects all Prio commands with 409: Conflict if Options -> BitTorrent -> Torrent Queueing is not enabled
                if (ex.InnerException is HttpException httpException && httpException.Response.StatusCode == HttpStatusCode.Conflict)
                {
                    return;
                }

                throw;
            }
        }

        public async Task SetForceStart(string hash, bool enabled, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/setForceStart")
                                                .Post()
                                                .AddFormParameter("hashes", hash)
                                                .AddFormParameter("value", enabled ? "true" : "false");
            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task AddTags(string hash, IEnumerable<string> tags, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/api/v2/torrents/addTags")
                .Post()
                .AddFormParameter("hashes", hash)
                .AddFormParameter("tags", string.Join(",", tags));
            await ProcessRequest(request, settings, cancellationToken);
        }

        private static HttpRequestBuilder BuildRequest(QBittorrentSettings settings)
        {
            var requestBuilder = new HttpRequestBuilder(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase)
            {
                LogResponseContent = true,
                StoreRequestCookie = false
            };

            if (settings.ApiKey.IsNotNullOrWhiteSpace())
            {
                requestBuilder.Headers["Authorization"] = $"Bearer {settings.ApiKey}";
            }
            else if (settings.Username.IsNotNullOrWhiteSpace() || settings.Password.IsNotNullOrWhiteSpace())
            {
                requestBuilder.NetworkCredential = new BasicNetworkCredential(settings.Username, settings.Password);
            }

            return requestBuilder;
        }

        private async Task<TResult> ProcessRequest<TResult>(HttpRequestBuilder requestBuilder, QBittorrentSettings settings, CancellationToken cancellationToken = default)
            where TResult : new()
        {
            var responseContent = await ProcessRequest(requestBuilder, settings, cancellationToken);

            return Json.Deserialize<TResult>(responseContent);
        }

        private async Task<string> ProcessRequest(HttpRequestBuilder requestBuilder, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            if (settings.ApiKey.IsNotNullOrWhiteSpace())
            {
                var requestWithApiKey = requestBuilder.Build();
                requestWithApiKey.LogResponseContent = true;

                try
                {
                    return (await _httpClient.ExecuteAsync(requestWithApiKey, cancellationToken)).Content;
                }
                catch (HttpException ex)
                {
                    if (ex.Response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        _logger.Debug(ex, "qbitTorrent authentication failed.");

                        throw new DownloadClientAuthenticationException("Failed to authenticate with qBittorrent.", ex);
                    }

                    throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", ex);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new DownloadClientException("Failed to connect to qBittorrent, please check your settings.", ex);
                }
            }

            await AuthenticateClient(requestBuilder, settings, cancellationToken: cancellationToken);

            var request = requestBuilder.Build();
            request.LogResponseContent = true;
            request.SuppressHttpErrorStatusCodes = [HttpStatusCode.Forbidden];

            try
            {
                var response = await _httpClient.ExecuteAsync(request, cancellationToken);

                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    _logger.Debug("Authentication required, logging in.");

                    await AuthenticateClient(requestBuilder, settings, true, cancellationToken);

                    request = requestBuilder.Build();

                    response = await _httpClient.ExecuteAsync(request, cancellationToken);
                }

                return response.Content;
            }
            catch (HttpException ex)
            {
                throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new DownloadClientException("Failed to connect to qBittorrent, please check your settings.", ex);
            }
        }

        private async Task AuthenticateClient(HttpRequestBuilder requestBuilder, QBittorrentSettings settings, bool reauthenticate = false, CancellationToken cancellationToken = default)
        {
            if (settings.Username.IsNullOrWhiteSpace() || settings.Password.IsNullOrWhiteSpace())
            {
                if (reauthenticate)
                {
                    throw new DownloadClientAuthenticationException("Failed to authenticate with qBittorrent.");
                }

                return;
            }

            var authKey = $"{requestBuilder.BaseUrl}:{settings.Username}:{settings.Password}";

            var cookies = _authCookieCache.Find(authKey);

            if (cookies == null || reauthenticate)
            {
                _authCookieCache.Remove(authKey);

                var authRequestBuilder = BuildRequest(settings);

                var authLoginRequest = authRequestBuilder.Resource("/api/v2/auth/login")
                    .Post()
                    .AddFormParameter("username", settings.Username ?? string.Empty)
                    .AddFormParameter("password", settings.Password ?? string.Empty)
                    .Build();

                HttpResponse response;
                try
                {
                    response = await _httpClient.ExecuteAsync(authLoginRequest, cancellationToken);
                }
                catch (HttpException ex)
                {
                    _logger.Debug(ex, "qbitTorrent authentication failed.");

                    if (ex.Response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        throw new DownloadClientAuthenticationException("Failed to authenticate with qBittorrent.", ex);
                    }

                    throw new DownloadClientException("Failed to connect to qBittorrent, please check your settings.", ex);
                }
                catch (WebException ex)
                {
                    throw new DownloadClientUnavailableException("Failed to connect to qBittorrent, please check your settings.", ex);
                }

                if (response.Content.IsNotNullOrWhiteSpace() && response.Content != "Ok.")
                {
                    // returns "Fails." on bad login
                    _logger.Debug("qbitTorrent authentication failed.");
                    throw new DownloadClientAuthenticationException("Failed to authenticate with qBittorrent.");
                }

                _logger.Debug("qBittorrent authentication succeeded.");

                cookies = response.GetCookies();

                _authCookieCache.Set(authKey, cookies);
            }

            requestBuilder.SetCookies(cookies);
        }
    }
}
