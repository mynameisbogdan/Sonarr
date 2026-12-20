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
    // API https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-Documentation

    public class QBittorrentProxyV1 : IQBittorrentProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;
        private readonly ICached<Dictionary<string, string>> _authCookieCache;

        public QBittorrentProxyV1(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
            _authCookieCache = cacheManager.GetCache<Dictionary<string, string>>(GetType(), "authCookies");
        }

        public async Task<bool> IsApiSupported(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            // We can do the api test without having to authenticate since v4.1 will return 404 on the request.
            var request = BuildRequest(settings).Resource("/version/api");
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

                if (response.HasHttpError)
                {
                    throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", new HttpException(response));
                }

                return true;
            }
            catch (WebException ex)
            {
                throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", ex);
            }
        }

        public async Task<Version> GetApiVersion(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            // Version request does not require authentication and will return 404 if it doesn't exist.
            var request = BuildRequest(settings).Resource("/version/api");
            var response = Version.Parse("1." + await ProcessRequest(request, settings, cancellationToken));

            return response;
        }

        public async Task<string> GetVersion(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            // Version request does not require authentication.
            var request = BuildRequest(settings).Resource("/version/qbittorrent");
            var response = (await ProcessRequest(request, settings, cancellationToken)).TrimStart('v');

            return response;
        }

        public async Task<QBittorrentPreferences> GetConfig(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/query/preferences");
            var response = await ProcessRequest<QBittorrentPreferences>(request, settings, cancellationToken);

            return response;
        }

        public async Task<List<QBittorrentTorrent>> GetTorrents(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/query/torrents");
            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddQueryParam("label", settings.TvCategory);
                request.AddQueryParam("category", settings.TvCategory);
            }

            var response = await ProcessRequest<List<QBittorrentTorrent>>(request, settings, cancellationToken);

            return response;
        }

        public async Task<bool> IsTorrentLoaded(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource($"/query/propertiesGeneral/{hash}");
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
            var request = BuildRequest(settings).Resource($"/query/propertiesGeneral/{hash}");
            var response = await ProcessRequest<QBittorrentTorrentProperties>(request, settings, cancellationToken);

            return response;
        }

        public async Task<List<QBittorrentTorrentFile>> GetTorrentFiles(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource($"/query/propertiesFiles/{hash}");
            var response = await ProcessRequest<List<QBittorrentTorrentFile>>(request, settings, cancellationToken);

            return response;
        }

        public async Task AddTorrentFromUrl(string torrentUrl, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/command/download")
                                                .Post()
                                                .AddFormParameter("urls", torrentUrl);

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddFormParameter("category", settings.TvCategory);
            }

            // Note: ForceStart is handled by separate api call
            if ((QBittorrentState)settings.InitialState == QBittorrentState.Start)
            {
                request.AddFormParameter("paused", false);
            }
            else if ((QBittorrentState)settings.InitialState == QBittorrentState.Stop)
            {
                request.AddFormParameter("paused", true);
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
            var request = BuildRequest(settings).Resource("/command/upload")
                                                .Post()
                                                .AddFormUpload("torrents", fileName, fileContent);

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddFormParameter("category", settings.TvCategory);
            }

            // Note: ForceStart is handled by separate api call
            if ((QBittorrentState)settings.InitialState == QBittorrentState.Start)
            {
                request.AddFormParameter("paused", false);
            }
            else if ((QBittorrentState)settings.InitialState == QBittorrentState.Stop)
            {
                request.AddFormParameter("paused", true);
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
            var request = BuildRequest(settings).Resource(removeData ? "/command/deletePerm" : "/command/delete")
                                                    .Post()
                                                    .AddFormParameter("hashes", hash);

            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task SetTorrentLabel(string hash, string label, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var setCategoryRequest = BuildRequest(settings).Resource("/command/setCategory")
                                                        .Post()
                                                        .AddFormParameter("hashes", hash)
                                                        .AddFormParameter("category", label);
            try
            {
                await ProcessRequest(setCategoryRequest, settings, cancellationToken);
            }
            catch (DownloadClientException ex)
            {
                // if setCategory fails due to method not being found, then try older setLabel command for qBittorrent < v.3.3.5
                if (ex.InnerException is HttpException httpException && httpException.Response.StatusCode == HttpStatusCode.NotFound)
                {
                    var setLabelRequest = BuildRequest(settings).Resource("/command/setLabel")
                                                                .Post()
                                                                .AddFormParameter("hashes", hash)
                                                                .AddFormParameter("label", label);

                    await ProcessRequest(setLabelRequest, settings, cancellationToken);
                }
            }
        }

        public async Task AddLabel(string label, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/command/addCategory")
                                                .Post()
                                                .AddFormParameter("category", label);
            await ProcessRequest(request, settings, cancellationToken);
        }

        public Task<Dictionary<string, QBittorrentLabel>> GetLabels(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("qBittorrent api v1 does not support getting all torrent categories");
        }

        public Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            // Not supported on api v1
            return Task.CompletedTask;
        }

        public async Task MoveTorrentToTopInQueue(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/command/topPrio")
                                                    .Post()
                                                    .AddFormParameter("hashes", hash);
            try
            {
                await ProcessRequest(request, settings, cancellationToken);
            }
            catch (DownloadClientException ex)
            {
                // qBittorrent rejects all Prio commands with 403: Forbidden if Options -> BitTorrent -> Torrent Queueing is not enabled
                if (ex.InnerException is HttpException httpException && httpException.Response.StatusCode == HttpStatusCode.Forbidden)
                {
                    return;
                }

                throw;
            }
        }

        public async Task SetForceStart(string hash, bool enabled, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("/command/setForceStart")
                                                .Post()
                                                .AddFormParameter("hashes", hash)
                                                .AddFormParameter("value", enabled ? "true" : "false");
            await ProcessRequest(request, settings, cancellationToken);
        }

        public Task AddTags(string hash, IEnumerable<string> tags, QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            // Not supported on api v1
            return Task.CompletedTask;
        }

        private HttpRequestBuilder BuildRequest(QBittorrentSettings settings)
        {
            var requestBuilder = new HttpRequestBuilder(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase)
            {
                LogResponseContent = true,
                NetworkCredential = new BasicNetworkCredential(settings.Username, settings.Password)
            };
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
            await AuthenticateClient(requestBuilder, settings, cancellationToken: cancellationToken);

            var request = requestBuilder.Build();
            request.LogResponseContent = true;
            request.SuppressHttpErrorStatusCodes = new[] { HttpStatusCode.Forbidden };

            HttpResponse response;
            try
            {
                response = await _httpClient.ExecuteAsync(request, cancellationToken);

                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    _logger.Debug("Authentication required, logging in.");

                    await AuthenticateClient(requestBuilder, settings, true, cancellationToken);

                    request = requestBuilder.Build();

                    response = await _httpClient.ExecuteAsync(request, cancellationToken);
                }
            }
            catch (HttpException ex)
            {
                throw new DownloadClientException("Failed to connect to qBittorrent, check your settings.", ex);
            }
            catch (WebException ex)
            {
                throw new DownloadClientException("Failed to connect to qBittorrent, please check your settings.", ex);
            }

            return response.Content;
        }

        private async Task AuthenticateClient(HttpRequestBuilder requestBuilder, QBittorrentSettings settings, bool reauthenticate = false, CancellationToken cancellationToken = default)
        {
            if (settings.Username.IsNullOrWhiteSpace() || settings.Password.IsNullOrWhiteSpace())
            {
                return;
            }

            var authKey = string.Format("{0}:{1}", requestBuilder.BaseUrl, settings.Password);

            var cookies = _authCookieCache.Find(authKey);

            if (cookies == null || reauthenticate)
            {
                _authCookieCache.Remove(authKey);

                var authLoginRequest = BuildRequest(settings).Resource("/login")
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
                    _logger.Debug("qbitTorrent authentication failed.");
                    if (ex.Response.StatusCode == HttpStatusCode.Forbidden)
                    {
                        throw new DownloadClientAuthenticationException("Failed to authenticate with qBittorrent.", ex);
                    }

                    throw new DownloadClientException("Failed to connect to qBittorrent, please check your settings.", ex);
                }
                catch (WebException ex)
                {
                    throw new DownloadClientUnavailableException("Failed to connect to qBittorrent, please check your settings.", ex);
                }

                if (response.Content != "Ok.")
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
