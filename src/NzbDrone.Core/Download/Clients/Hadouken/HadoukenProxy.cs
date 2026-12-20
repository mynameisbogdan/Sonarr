using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download.Clients.Hadouken.Models;

namespace NzbDrone.Core.Download.Clients.Hadouken
{
    public interface IHadoukenProxy
    {
        Task<HadoukenSystemInfo> GetSystemInfo(HadoukenSettings settings, CancellationToken cancellationToken = default);
        Task<HadoukenTorrent[]> GetTorrents(HadoukenSettings settings, CancellationToken cancellationToken = default);
        Task<IReadOnlyDictionary<string, object>> GetConfig(HadoukenSettings settings, CancellationToken cancellationToken = default);
        Task<string> AddTorrentFile(HadoukenSettings settings, byte[] fileContent, CancellationToken cancellationToken = default);
        Task AddTorrentUri(HadoukenSettings settings, string torrentUrl, CancellationToken cancellationToken = default);
        Task RemoveTorrent(HadoukenSettings settings, string downloadId, CancellationToken cancellationToken = default);
        Task RemoveTorrentAndData(HadoukenSettings settings, string downloadId, CancellationToken cancellationToken = default);
    }

    public class HadoukenProxy : IHadoukenProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public HadoukenProxy(IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<HadoukenSystemInfo> GetSystemInfo(HadoukenSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest<HadoukenSystemInfo>(settings, "core.getSystemInfo", cancellationToken);
        }

        public async Task<HadoukenTorrent[]> GetTorrents(HadoukenSettings settings, CancellationToken cancellationToken = default)
        {
            var result = await ProcessRequest<HadoukenTorrentResponse>(settings, "webui.list", cancellationToken);

            return GetTorrents(result.Torrents);
        }

        public async Task<IReadOnlyDictionary<string, object>> GetConfig(HadoukenSettings settings, CancellationToken cancellationToken = default)
        {
            return await ProcessRequest<IReadOnlyDictionary<string, object>>(settings, "webui.getSettings", cancellationToken);
        }

        public Task<string> AddTorrentFile(HadoukenSettings settings, byte[] fileContent, CancellationToken cancellationToken = default)
        {
            return ProcessRequest<string>(settings, "webui.addTorrent", cancellationToken, "file", Convert.ToBase64String(fileContent), new { label = settings.Category });
        }

        public async Task AddTorrentUri(HadoukenSettings settings, string torrentUrl, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<string>(settings, "webui.addTorrent", cancellationToken, "url", torrentUrl, new { label = settings.Category });
        }

        public async Task RemoveTorrent(HadoukenSettings settings, string downloadId, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<bool>(settings, "webui.perform", cancellationToken, "remove", new string[] { downloadId });
        }

        public async Task RemoveTorrentAndData(HadoukenSettings settings, string downloadId, CancellationToken cancellationToken = default)
        {
            await ProcessRequest<bool>(settings, "webui.perform", cancellationToken, "removedata", new string[] { downloadId });
        }

        private async Task<T> ProcessRequest<T>(HadoukenSettings settings, string method, CancellationToken cancellationToken = default, params object[] parameters)
        {
            var baseUrl = HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase);
            baseUrl = HttpUri.CombinePath(baseUrl, "api");

            var requestBuilder = new JsonRpcRequestBuilder(baseUrl, method, parameters);
            requestBuilder.LogResponseContent = true;
            requestBuilder.NetworkCredential = new BasicNetworkCredential(settings.Username, settings.Password);
            requestBuilder.Headers.Add("Accept-Encoding", "gzip,deflate");

            var httpRequest = requestBuilder.Build();
            HttpResponse response;

            try
            {
                response = await _httpClient.ExecuteAsync(httpRequest, cancellationToken);
            }
            catch (HttpException ex)
            {
                throw new DownloadClientException("Unable to connect to Hadouken, please check your settings", ex);
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to Hadouken, certificate validation failed.", ex);
                }

                throw new DownloadClientUnavailableException("Unable to connect to Hadouken, please check your settings", ex);
            }

            var result = Json.Deserialize<JsonRpcResponse<T>>(response.Content);

            if (result.Error != null)
            {
                throw new DownloadClientException("Error response received from Hadouken: {0}", result.Error.ToString());
            }

            return result.Result;
        }

        private HadoukenTorrent[] GetTorrents(object[][] torrentsRaw)
        {
            if (torrentsRaw == null)
            {
                return Array.Empty<HadoukenTorrent>();
            }

            var torrents = new List<HadoukenTorrent>();

            foreach (var item in torrentsRaw)
            {
                var torrent = MapTorrent(item);
                if (torrent != null)
                {
                    torrent.IsFinished = torrent.Progress >= 1000;
                    torrents.Add(torrent);
                }
            }

            return torrents.ToArray();
        }

        private HadoukenTorrent MapTorrent(object[] item)
        {
            HadoukenTorrent torrent = null;

            try
            {
                torrent = new HadoukenTorrent()
                {
                    InfoHash = Convert.ToString(item[0]),
                    State = ParseState(Convert.ToInt32(item[1])),
                    Name = Convert.ToString(item[2]),
                    TotalSize = Convert.ToInt64(item[3]),
                    Progress = Convert.ToDouble(item[4]),
                    DownloadedBytes = Convert.ToInt64(item[5]),
                    UploadedBytes = Convert.ToInt64(item[6]),
                    DownloadRate = Convert.ToInt64(item[9]),
                    Label = Convert.ToString(item[11]),
                    Error = Convert.ToString(item[21]),
                    SavePath = Convert.ToString(item[26])
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error(ex, "Failed to map Hadouken torrent data.");
            }

            return torrent;
        }

        private HadoukenTorrentState ParseState(int state)
        {
            if ((state & 1) == 1)
            {
                return HadoukenTorrentState.Downloading;
            }
            else if ((state & 2) == 2)
            {
                return HadoukenTorrentState.CheckingFiles;
            }
            else if ((state & 32) == 32)
            {
                return HadoukenTorrentState.Paused;
            }
            else if ((state & 64) == 64)
            {
                return HadoukenTorrentState.QueuedForChecking;
            }

            return HadoukenTorrentState.Unknown;
        }
    }
}
