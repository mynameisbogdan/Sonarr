using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;

namespace NzbDrone.Core.Download.Clients.Deluge
{
    public interface IDelugeProxy
    {
        Task<string> GetVersion(DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<Dictionary<string, object>> GetConfig(DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<DelugeTorrent[]> GetTorrents(DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<DelugeTorrent[]> GetTorrentsByLabel(string label, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<string[]> GetMethods(DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<string[]> GetAvailableLabels(DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<DelugeLabel> GetLabelOptions(DelugeSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentLabel(string hash, string label, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentConfiguration(string hash, string key, object value, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task AddLabel(string label, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<string> AddTorrentFromMagnet(string magnetLink, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<string> AddTorrentFromFile(string filename, byte[] fileContent, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task<bool> RemoveTorrent(string hash, bool removeData, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task MoveTorrentToTopInQueue(string hash, DelugeSettings settings, CancellationToken cancellationToken = default);
        Task ReconnectToDaemon(DelugeSettings settings, CancellationToken cancellationToken = default);
    }

    public class DelugeProxy : IDelugeProxy
    {
        private static readonly string[] RequiredProperties = new string[] { "hash", "name", "state", "progress", "eta", "message", "is_finished", "save_path", "total_size", "total_done", "time_added", "active_time", "ratio", "is_auto_managed", "stop_at_ratio", "remove_at_ratio", "stop_ratio" };

        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        private readonly ICached<Dictionary<string, string>> _authCookieCache;

        public DelugeProxy(ICacheManager cacheManager, IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _authCookieCache = cacheManager.GetCache<Dictionary<string, string>>(GetType(), "authCookies");
        }

        public async Task<string> GetVersion(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var methods = await GetMethods(settings, cancellationToken);

            if (methods.Contains("daemon.get_version"))
            {
                return await ProcessRequest<string>(settings, "daemon.get_version", cancellationToken);
            }

            return await ProcessRequest<string>(settings, "daemon.info", cancellationToken);
        }

        public async Task<Dictionary<string, object>> GetConfig(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<Dictionary<string, object>>(settings, "core.get_config", cancellationToken);

            return response;
        }

        public async Task<DelugeTorrent[]> GetTorrents(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var filter = new Dictionary<string, object>();

            // TODO: get_torrents_status returns the files as well, which starts to cause deluge timeouts when you get enough season packs.
            // var response = await ProcessRequest<Dictionary<String, DelugeTorrent>>(settings, "core.get_torrents_status", filter, new String[0]);
            var response = await ProcessRequest<DelugeUpdateUIResult>(settings, "web.update_ui", cancellationToken, RequiredProperties, filter);

            return GetTorrents(response);
        }

        public async Task<DelugeTorrent[]> GetTorrentsByLabel(string label, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var filter = new Dictionary<string, object>();
            filter.Add("label", label);

            // var response = await ProcessRequest<Dictionary<String, DelugeTorrent>>(settings, "core.get_torrents_status", filter, new String[0]);
            var response = await ProcessRequest<DelugeUpdateUIResult>(settings, "web.update_ui", cancellationToken, RequiredProperties, filter);

            return GetTorrents(response);
        }

        public async Task<string[]> GetMethods(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<string[]>(settings, "system.listMethods", cancellationToken);

            return response;
        }

        public async Task<string> AddTorrentFromMagnet(string magnetLink, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            dynamic options = new ExpandoObject();

            options.add_paused = settings.AddPaused;
            options.remove_at_ratio = false;

            if (settings.DownloadDirectory.IsNotNullOrWhiteSpace())
            {
              options.download_location = settings.DownloadDirectory;
            }

            if (settings.CompletedDirectory.IsNotNullOrWhiteSpace())
            {
              options.move_completed_path = settings.CompletedDirectory;
              options.move_completed = true;
            }

            var response = await ProcessRequest<string>(settings, "core.add_torrent_magnet", cancellationToken, magnetLink, options);

            return response;
        }

        public async Task<string> AddTorrentFromFile(string filename, byte[] fileContent, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            dynamic options = new ExpandoObject();

            options.add_paused = settings.AddPaused;
            options.remove_at_ratio = false;

            if (settings.DownloadDirectory.IsNotNullOrWhiteSpace())
            {
              options.download_location = settings.DownloadDirectory;
            }

            if (settings.CompletedDirectory.IsNotNullOrWhiteSpace())
            {
              options.move_completed_path = settings.CompletedDirectory;
              options.move_completed = true;
            }

            var response = await ProcessRequest<string>(settings, "core.add_torrent_file", cancellationToken, filename, fileContent, options);

            return response;
        }

        public async Task<bool> RemoveTorrent(string hash, bool removeData, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<bool>(settings, "core.remove_torrent", cancellationToken, hash, removeData);

            return response;
        }

        public async Task MoveTorrentToTopInQueue(string hash, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<object>(settings, "core.queue_top", cancellationToken, (object)new string[] { hash });
        }

        public async Task<string[]> GetAvailableLabels(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<string[]>(settings, "label.get_labels", cancellationToken);

            return response;
        }

        public async Task<DelugeLabel> GetLabelOptions(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<DelugeLabel>(settings, "label.get_options", cancellationToken, settings.TvCategory);

            return response;
        }

        public async Task SetTorrentConfiguration(string hash, string key, object value, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var arguments = new Dictionary<string, object>();
            arguments.Add(key, value);

            await ProcessRequest<object>(settings, "core.set_torrent_options", cancellationToken, new string[] { hash }, arguments);
        }

        public async Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            if (seedConfiguration == null)
            {
                return;
            }

            var ratioArguments = new Dictionary<string, object>();

            if (seedConfiguration.Ratio != null)
            {
                ratioArguments.Add("stop_ratio", seedConfiguration.Ratio.Value);
                ratioArguments.Add("stop_at_ratio", 1);
            }

            await ProcessRequest<object>(settings, "core.set_torrent_options", cancellationToken, new[] { hash }, ratioArguments);
        }

        public async Task AddLabel(string label, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<object>(settings, "label.add", cancellationToken, label);
        }

        public async Task SetTorrentLabel(string hash, string label, DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<object>(settings, "label.set_torrent", cancellationToken, hash, label);
        }

        public async Task ReconnectToDaemon(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<string>(settings, "web.disconnect", cancellationToken);
            await ConnectDaemon(await BuildRequest(settings, cancellationToken), cancellationToken);
        }

        private async Task<JsonRpcRequestBuilder> BuildRequest(DelugeSettings settings, CancellationToken cancellationToken = default)
        {
            var url = HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase);

            var requestBuilder = new JsonRpcRequestBuilder(url);
            requestBuilder.LogResponseContent = true;

            requestBuilder.Resource("json");
            requestBuilder.PostProcess += r => r.RequestTimeout = TimeSpan.FromSeconds(15);

            await AuthenticateClient(requestBuilder, settings, cancellationToken: cancellationToken);

            return requestBuilder;
        }

        protected async Task<TResult> ProcessRequest<TResult>(DelugeSettings settings, string method, CancellationToken cancellationToken = default, params object[] arguments)
        {
            var requestBuilder = await BuildRequest(settings, cancellationToken);

            var response = await ExecuteRequest<TResult>(requestBuilder, method, cancellationToken, arguments);

            if (response.Error != null)
            {
                var error = response.Error.ToObject<DelugeError>();
                if (error.Code == 1 || error.Code == 2)
                {
                    await AuthenticateClient(requestBuilder, settings, true, cancellationToken);

                    response = await ExecuteRequest<TResult>(requestBuilder, method, cancellationToken, arguments);

                    if (response.Error == null)
                    {
                        return response.Result;
                    }

                    error = response.Error.ToObject<DelugeError>();

                    throw new DownloadClientAuthenticationException(error.Message);
                }

                throw new DelugeException(error.Message, error.Code);
            }

            return response.Result;
        }

        private async Task<JsonRpcResponse<TResult>> ExecuteRequest<TResult>(JsonRpcRequestBuilder requestBuilder, string method, CancellationToken cancellationToken = default, params object[] arguments)
        {
            var request = requestBuilder.Call(method, arguments).Build();

            HttpResponse response;
            try
            {
                response = await _httpClient.ExecuteAsync(request, cancellationToken);

                return Json.Deserialize<JsonRpcResponse<TResult>>(response.Content);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == HttpStatusCode.RequestTimeout)
                {
                    _logger.Debug("Deluge timeout during request, daemon connection may have been broken. Attempting to reconnect.");
                    return new JsonRpcResponse<TResult>()
                    {
                        Error = JToken.Parse("{ Code = 2 }")
                    };
                }
                else
                {
                    throw new DownloadClientException("Unable to connect to Deluge, please check your settings", ex);
                }
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to Deluge, certificate validation failed.", ex);
                }

                throw new DownloadClientUnavailableException("Unable to connect to Deluge, please check your settings", ex);
            }
        }

        private void VerifyResponse<TResult>(JsonRpcResponse<TResult> response)
        {
            if (response.Error != null)
            {
                var error = response.Error.ToObject<DelugeError>();
                throw new DelugeException(error.Message, error.Code);
            }
        }

        private async Task AuthenticateClient(JsonRpcRequestBuilder requestBuilder, DelugeSettings settings, bool reauthenticate = false, CancellationToken cancellationToken = default)
        {
            var authKey = string.Format("{0}:{1}", requestBuilder.BaseUrl, settings.Password);

            var cookies = _authCookieCache.Find(authKey);

            if (cookies == null || reauthenticate)
            {
                _authCookieCache.Remove(authKey);

                var authLoginRequest = requestBuilder.Call("auth.login", settings.Password).Build();
                var response = await _httpClient.ExecuteAsync(authLoginRequest, cancellationToken);
                var result = Json.Deserialize<JsonRpcResponse<bool>>(response.Content);
                if (!result.Result)
                {
                    _logger.Debug("Deluge authentication failed.");
                    throw new DownloadClientAuthenticationException("Failed to authenticate with Deluge.");
                }

                _logger.Debug("Deluge authentication succeeded.");

                cookies = response.GetCookies();

                _authCookieCache.Set(authKey, cookies);

                requestBuilder.SetCookies(cookies);

                await ConnectDaemon(requestBuilder, cancellationToken);
            }
            else
            {
                requestBuilder.SetCookies(cookies);
            }
        }

        private async Task ConnectDaemon(JsonRpcRequestBuilder requestBuilder, CancellationToken cancellationToken = default)
        {
            var resultConnected = await ExecuteRequest<bool>(requestBuilder, "web.connected", cancellationToken);
            VerifyResponse(resultConnected);

            if (resultConnected.Result)
            {
                return;
            }

            var resultHosts = await ExecuteRequest<List<object[]>>(requestBuilder, "web.get_hosts", cancellationToken);
            VerifyResponse(resultHosts);

            if (resultHosts.Result != null)
            {
                // The returned list contains the id, ip, port and status of each available connection. We want the 127.0.0.1
                var connection = resultHosts.Result.FirstOrDefault(v => (v[1] as string) == "127.0.0.1");

                if (connection != null)
                {
                    var resultConnect = await ExecuteRequest<object>(requestBuilder, "web.connect", cancellationToken, new object[] { connection[0] });
                    VerifyResponse(resultConnect);

                    return;
                }
            }

            throw new DownloadClientException("Failed to connect to Deluge daemon.");
        }

        private DelugeTorrent[] GetTorrents(DelugeUpdateUIResult result)
        {
            if (result.Torrents == null)
            {
                return Array.Empty<DelugeTorrent>();
            }

            return result.Torrents.Values.ToArray();
        }
    }
}
