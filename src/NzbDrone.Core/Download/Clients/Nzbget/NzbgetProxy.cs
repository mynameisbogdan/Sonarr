using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;

namespace NzbDrone.Core.Download.Clients.Nzbget
{
    public interface INzbgetProxy
    {
        string GetBaseUrl(NzbgetSettings settings, string relativePath = null);
        Task<string> DownloadNzb(byte[] nzbData, string title, string category, int priority, bool addPaused, NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task<NzbgetGlobalStatus> GetGlobalStatus(NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task<List<NzbgetQueueItem>> GetQueue(NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task<List<NzbgetHistoryItem>> GetHistory(NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task<string> GetVersion(NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task<Dictionary<string, string>> GetConfig(NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task RemoveItem(string id, NzbgetSettings settings, CancellationToken cancellationToken = default);
        Task RetryDownload(string id, NzbgetSettings settings, CancellationToken cancellationToken = default);
    }

    public class NzbgetProxy : INzbgetProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        private readonly ICached<string> _versionCache;

        public NzbgetProxy(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _versionCache = cacheManager.GetCache<string>(GetType(), "versions");
        }

        public string GetBaseUrl(NzbgetSettings settings, string relativePath = null)
        {
            var baseUrl = HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase);
            baseUrl = HttpUri.CombinePath(baseUrl, relativePath);

            return baseUrl;
        }

        private async Task<bool> HasVersion(int minimumVersion, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            var versionString = _versionCache.Find(GetBaseUrl(settings)) ?? await GetVersion(settings, cancellationToken);

            var version = int.Parse(versionString.Split(new[] { '.', '-' })[0]);

            return version >= minimumVersion;
        }

        public async Task<string> DownloadNzb(byte[] nzbData, string title, string category, int priority, bool addPaused, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            if (await HasVersion(16, settings, cancellationToken))
            {
                var droneId = Guid.NewGuid().ToString().Replace("-", "");
                var response = await ProcessRequest<int>(settings, "append", cancellationToken, title, nzbData, category, priority, false, addPaused, string.Empty, 0, "all", new string[] { "drone", droneId });
                if (response <= 0)
                {
                    return null;
                }

                return droneId;
            }
            else if (await HasVersion(13, settings, cancellationToken))
            {
                return await DownloadNzbLegacy13(nzbData, title, category, priority, settings, cancellationToken);
            }
            else
            {
                return await DownloadNzbLegacy12(nzbData, title, category, priority, settings, cancellationToken);
            }
        }

        private async Task<string> DownloadNzbLegacy13(byte[] nzbData, string title, string category, int priority, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<int>(settings, "append", cancellationToken, title, nzbData, category, priority, false, false, string.Empty, 0, "all");
            if (response <= 0)
            {
                return null;
            }

            var queue = await GetQueue(settings, cancellationToken);
            var item = queue.FirstOrDefault(q => q.NzbId == response);

            if (item == null)
            {
                return null;
            }

            var droneId = Guid.NewGuid().ToString().Replace("-", "");
            var editResult = await EditQueue("GroupSetParameter", 0, "drone=" + droneId, item.NzbId, settings, cancellationToken);
            if (editResult)
            {
                _logger.Debug("Nzbget download drone parameter set to: {0}", droneId);
            }

            return droneId;
        }

        private async Task<string> DownloadNzbLegacy12(byte[] nzbData, string title, string category, int priority, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<bool>(settings, "append", cancellationToken, title, category, priority, false, nzbData);
            if (!response)
            {
                return null;
            }

            var queue = await GetQueue(settings, cancellationToken);
            var item = queue.FirstOrDefault(q => q.NzbName == title.Substring(0, title.Length - 4));

            if (item == null)
            {
                return null;
            }

            var droneId = Guid.NewGuid().ToString().Replace("-", "");
            var editResult = await EditQueue("GroupSetParameter", 0, "drone=" + droneId, item.LastId, settings, cancellationToken);

            if (editResult)
            {
                _logger.Debug("Nzbget download drone parameter set to: {0}", droneId);
            }

            return droneId;
        }

        public async Task<NzbgetGlobalStatus> GetGlobalStatus(NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest<NzbgetGlobalStatus>(settings, "status", cancellationToken);
        }

        public async Task<List<NzbgetQueueItem>> GetQueue(NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest<List<NzbgetQueueItem>>(settings, "listgroups", cancellationToken);
        }

        public async Task<List<NzbgetHistoryItem>> GetHistory(NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest<List<NzbgetHistoryItem>>(settings, "history", cancellationToken);
        }

        public async Task<string> GetVersion(NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ProcessRequest<string>(settings, "version", cancellationToken);

            _versionCache.Set(GetBaseUrl(settings), response, TimeSpan.FromDays(1));

            return response;
        }

        public async Task<Dictionary<string, string>> GetConfig(NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            return (await ProcessRequest<List<NzbgetConfigItem>>(settings, "config", cancellationToken)).ToDictionary(v => v.Name, v => v.Value);
        }

        public async Task RemoveItem(string id, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            var queue = await GetQueue(settings, cancellationToken);
            var history = await GetHistory(settings, cancellationToken);

            NzbgetQueueItem queueItem;
            NzbgetHistoryItem historyItem;

            if (id.Length < 10 && int.TryParse(id, out var nzbId))
            {
                // Download wasn't grabbed by Sonarr, so the id is the NzbId reported by nzbget.
                queueItem = queue.SingleOrDefault(h => h.NzbId == nzbId);
                historyItem = history.SingleOrDefault(h => h.Id == nzbId);
            }
            else
            {
                queueItem = queue.SingleOrDefault(h => h.Parameters.Any(p => p.Name == "drone" && id == (p.Value as string)));
                historyItem = history.SingleOrDefault(h => h.Parameters.Any(p => p.Name == "drone" && id == (p.Value as string)));
            }

            if (queueItem != null)
            {
                if (!await EditQueue("GroupFinalDelete", 0, "", queueItem.NzbId, settings, cancellationToken))
                {
                    _logger.Warn("Failed to remove item from nzbget queue, {0} [{1}]", queueItem.NzbName, queueItem.NzbId);
                }
            }
            else if (historyItem != null)
            {
                if (!await EditQueue("HistoryDelete", 0, "", historyItem.Id, settings, cancellationToken))
                {
                    _logger.Warn("Failed to remove item from nzbget history, {0} [{1}]", historyItem.Name, historyItem.Id);
                }
            }
            else
            {
                _logger.Warn("Unable to remove item from nzbget, Unknown ID: {0}", id);
                return;
            }
        }

        public async Task RetryDownload(string id, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            var history = await GetHistory(settings, cancellationToken);
            var item = history.SingleOrDefault(h => h.Parameters.SingleOrDefault(p => p.Name == "drone" && id == (p.Value as string)) != null);

            if (item == null)
            {
                _logger.Warn("Unable to return item to queue, Unknown ID: {0}", id);
                return;
            }

            if (!await EditQueue("HistoryRedownload", 0, "", item.Id, settings, cancellationToken))
            {
                _logger.Warn("Failed to return item to queue from history, {0} [{1}]", item.Name, item.Id);
            }
        }

        private async Task<bool> EditQueue(string command, int offset, string editText, int id, NzbgetSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest<bool>(settings, "editqueue", cancellationToken, command, offset, editText, id);
        }

        private async Task<T> ProcessRequest<T>(NzbgetSettings settings, string method, CancellationToken cancellationToken = default,  params object[] parameters)
        {
            var baseUrl = GetBaseUrl(settings, "jsonrpc");

            var requestBuilder = new JsonRpcRequestBuilder(baseUrl, method, parameters);
            requestBuilder.LogResponseContent = true;
            requestBuilder.NetworkCredential = new BasicNetworkCredential(settings.Username, settings.Password);

            var httpRequest = requestBuilder.Build();

            HttpResponse response;
            try
            {
                response = await _httpClient.ExecuteAsync(httpRequest, cancellationToken);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new DownloadClientAuthenticationException("Authentication failed for NzbGet, please check your settings", ex);
                }

                throw new DownloadClientException("Unable to connect to NzbGet. " + ex.Message, ex);
            }
            catch (HttpRequestException ex)
            {
                throw new DownloadClientUnavailableException("Unable to connect to NzbGet. " + ex.Message, ex);
            }

            var result = Json.Deserialize<JsonRpcResponse<T>>(response.Content);

            if (result.Error != null)
            {
                throw new DownloadClientException("Error response received from nzbget: {0}", result.Error.ToString());
            }

            return result.Result;
        }
    }
}
