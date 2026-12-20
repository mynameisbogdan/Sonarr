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

namespace NzbDrone.Core.Download.Clients.UTorrent
{
    public interface IUTorrentProxy
    {
        Task<int> GetVersion(UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task<Dictionary<string, string>> GetConfig(UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task<UTorrentResponse> GetTorrents(string cacheID, UTorrentSettings settings, CancellationToken cancellationToken = default);

        Task AddTorrentFromUrl(string torrentUrl, UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentFromFile(string fileName, byte[] fileContent, UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, UTorrentSettings settings, CancellationToken cancellationToken = default);

        Task RemoveTorrent(string hash, bool removeData, UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentLabel(string hash, string label, UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task RemoveTorrentLabel(string hash, string label, UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task MoveTorrentToTopInQueue(string hash, UTorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetState(string hash, UTorrentState state, UTorrentSettings settings, CancellationToken cancellationToken = default);
    }

    public class UTorrentProxy : IUTorrentProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        private readonly ICached<Dictionary<string, string>> _authCookieCache;
        private readonly ICached<string> _authTokenCache;

        public UTorrentProxy(ICacheManager cacheManager, IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _authCookieCache = cacheManager.GetCache<Dictionary<string, string>>(GetType(), "authCookies");
            _authTokenCache = cacheManager.GetCache<string>(GetType(), "authTokens");
        }

        public async Task<int> GetVersion(UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "getsettings");

            var result = await ProcessRequest(requestBuilder, settings, cancellationToken);

            return result.Build;
        }

        public async Task<Dictionary<string, string>> GetConfig(UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "getsettings");

            var result = await ProcessRequest(requestBuilder, settings, cancellationToken);

            var configuration = new Dictionary<string, string>();

            foreach (var configItem in result.Settings)
            {
                configuration.Add(configItem[0].ToString(), configItem[2].ToString());
            }

            return configuration;
        }

        public async Task<UTorrentResponse> GetTorrents(string cacheId, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("list", 1);

            if (cacheId.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddQueryParam("cid", cacheId);
            }

            var result = await ProcessRequest(requestBuilder, settings, cancellationToken);

            return result;
        }

        public async Task AddTorrentFromUrl(string torrentUrl, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "add-url")
                .AddQueryParam("s", torrentUrl);

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task AddTorrentFromFile(string fileName, byte[] fileContent, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .Post()
                .AddQueryParam("action", "add-file")
                .AddQueryParam("path", string.Empty)
                .AddFormUpload("torrent_file", fileName, fileContent);

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            if (seedConfiguration == null)
            {
                return;
            }

            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "setprops")
                .AddQueryParam("hash", hash);

            requestBuilder.AddQueryParam("s", "seed_override")
                          .AddQueryParam("v", 1);

            if (seedConfiguration.Ratio != null)
            {
                requestBuilder.AddQueryParam("s", "seed_ratio")
                              .AddQueryParam("v", Convert.ToInt32(seedConfiguration.Ratio.Value * 1000));
            }

            if (seedConfiguration.SeedTime != null)
            {
                requestBuilder.AddQueryParam("s", "seed_time")
                              .AddQueryParam("v", Convert.ToInt32(seedConfiguration.SeedTime.Value.TotalSeconds));
            }

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task RemoveTorrent(string hash, bool removeData, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", removeData ? "removedata" : "remove")
                .AddQueryParam("hash", hash);

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task SetTorrentLabel(string hash, string label, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "setprops")
                .AddQueryParam("hash", hash);

            requestBuilder.AddQueryParam("s", "label")
                          .AddQueryParam("v", label);

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task RemoveTorrentLabel(string hash, string label, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "setprops")
                .AddQueryParam("hash", hash);

            requestBuilder.AddQueryParam("s", "label")
                          .AddQueryParam("v", label)
                          .AddQueryParam("s", "label")
                          .AddQueryParam("v", "");

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task MoveTorrentToTopInQueue(string hash, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", "queuetop")
                .AddQueryParam("hash", hash);

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        public async Task SetState(string hash, UTorrentState state, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings)
                .AddQueryParam("action", state.ToString().ToLowerInvariant())
                .AddQueryParam("hash", hash);

            await ProcessRequest(requestBuilder, settings, cancellationToken);
        }

        private HttpRequestBuilder BuildRequest(UTorrentSettings settings)
        {
            var requestBuilder = new HttpRequestBuilder(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase)
                .Resource("/gui/")
                .KeepAlive()
                .SetHeader("Cache-Control", "no-cache")
                .Accept(HttpAccept.Json);

            requestBuilder.LogResponseContent = true;
            requestBuilder.NetworkCredential = new BasicNetworkCredential(settings.Username, settings.Password);

            return requestBuilder;
        }

        public async Task<UTorrentResponse> ProcessRequest(HttpRequestBuilder requestBuilder, UTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            await AuthenticateClient(requestBuilder, settings, cancellationToken: cancellationToken);

            var request = requestBuilder.Build();

            HttpResponse response;
            try
            {
                response = await _httpClient.ExecuteAsync(request, cancellationToken);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == HttpStatusCode.BadRequest || ex.Response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    _logger.Debug("Authentication required, logging in.");

                    await AuthenticateClient(requestBuilder, settings, true, cancellationToken);

                    request = requestBuilder.Build();

                    response = await _httpClient.ExecuteAsync(request, cancellationToken);
                }
                else
                {
                    throw new DownloadClientException("Unable to connect to uTorrent, please check your settings", ex);
                }
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to uTorrent, certificate validation failed.", ex);
                }

                throw new DownloadClientException("Unable to connect to uTorrent, please check your settings", ex);
            }

            return Json.Deserialize<UTorrentResponse>(response.Content);
        }

        private async Task AuthenticateClient(HttpRequestBuilder requestBuilder, UTorrentSettings settings, bool reauthenticate = false, CancellationToken cancellationToken = default)
        {
            var authKey = string.Format("{0}:{1}", requestBuilder.BaseUrl, settings.Password);

            var cookies = _authCookieCache.Find(authKey);
            var authToken = _authTokenCache.Find(authKey);

            if (cookies == null || authToken == null || reauthenticate)
            {
                _authCookieCache.Remove(authKey);
                _authTokenCache.Remove(authKey);

                var authLoginRequest = BuildRequest(settings).Resource("/gui/token.html").Build();

                HttpResponse response;
                try
                {
                    response = await _httpClient.ExecuteAsync(authLoginRequest, cancellationToken);
                    _logger.Debug("uTorrent authentication succeeded.");

                    var xmlDoc = new System.Xml.XmlDocument();
                    xmlDoc.LoadXml(response.Content);

                    authToken = xmlDoc.FirstChild.FirstChild.InnerText;
                }
                catch (HttpException ex)
                {
                    if (ex.Response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        _logger.Debug("uTorrent authentication failed.");
                        throw new DownloadClientAuthenticationException("Failed to authenticate with uTorrent.");
                    }

                    throw new DownloadClientException("Unable to connect to uTorrent, please check your settings", ex);
                }
                catch (WebException ex)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to uTorrent, please check your settings", ex);
                }

                cookies = response.GetCookies();

                _authCookieCache.Set(authKey, cookies);
                _authTokenCache.Set(authKey, authToken);
            }

            requestBuilder.SetCookies(cookies);
            requestBuilder.AddPrefixQueryParam("token", authToken, true);
        }
    }
}
