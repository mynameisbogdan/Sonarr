using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Clients.RQBit.ResponseModels;

namespace NzbDrone.Core.Download.Clients.RQBit
{
    public interface IRQbitProxy
    {
        Task<bool> IsApiSupported(RQbitSettings settings, CancellationToken cancellationToken = default);
        Task<string> GetVersion(RQbitSettings settings, CancellationToken cancellationToken = default);
        Task<List<RQBitTorrent>> GetTorrents(RQbitSettings settings, CancellationToken cancellationToken = default);
        Task RemoveTorrent(string hash, bool removeData, RQbitSettings settings, CancellationToken cancellationToken = default);
        Task<string> AddTorrentFromUrl(string torrentUrl, RQbitSettings settings, CancellationToken cancellationToken = default);
        Task<string> AddTorrentFromFile(string fileName, byte[] fileContent, RQbitSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentLabel(string hash, string label, RQbitSettings settings, CancellationToken cancellationToken = default);
        Task<bool> HasHashTorrent(string hash, RQbitSettings settings, CancellationToken cancellationToken = default);
    }

    public class RQbitProxy : IRQbitProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public RQbitProxy(IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<bool> IsApiSupported(RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("");
            request.SuppressHttpError = true;

            try
            {
                var response = await _httpClient.GetAsync(request.Build(), cancellationToken);

                // Check if we can connect and get a valid response
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    var rootResponse = JsonConvert.DeserializeObject<RootResponse>(response.Content);
                    return rootResponse?.Version.IsNotNullOrWhiteSpace() ?? false;
                }

                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Debug(ex, "RQBit API not supported or not reachable");
                return false;
            }
        }

        public async Task<string> GetVersion(RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("");
            var response = await _httpClient.GetAsync(request.Build(), cancellationToken);

            if (response.StatusCode == HttpStatusCode.OK)
            {
                var rootResponse = JsonConvert.DeserializeObject<RootResponse>(response.Content);
                return rootResponse.Version;
            }
            else
            {
                _logger.Error("Failed to get torrent version");
            }

            return string.Empty;
        }

        public async Task<List<RQBitTorrent>> GetTorrents(RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var result = new List<RQBitTorrent>();
            var request = BuildRequest(settings).Resource("/torrents?with_stats=true");
            var response = await _httpClient.GetAsync(request.Build(), cancellationToken);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                _logger.Error("Failed to get torrent list with stats");
                return result;
            }

            var torrentListWithStats = JsonConvert.DeserializeObject<ListTorrentsWithStatsResponse>(response.Content);

            if (torrentListWithStats?.Torrents != null)
            {
                foreach (var torrentWithStats in torrentListWithStats.Torrents)
                {
                    try
                    {
                        var torrent = new RQBitTorrent();
                        torrent.Id = torrentWithStats.Id;
                        torrent.Name = torrentWithStats.Name;
                        torrent.Hash = torrentWithStats.InfoHash;
                        torrent.TotalSize = torrentWithStats.Stats.TotalBytes;
                        torrent.Path = torrentWithStats.OutputFolder;

                        if (!torrentWithStats.OutputFolder.EndsWith(torrentWithStats.Name))
                        {
                            torrent.Path += torrentWithStats.Name;
                        }

                        var statsLive = torrentWithStats.Stats.Live;
                        if (statsLive?.DownloadSpeed != null)
                        {
                            // Convert mib/sec to bytes per second
                            torrent.DownRate = (long)(statsLive.DownloadSpeed.Mbps * 1048576);
                        }

                        torrent.RemainingSize = torrentWithStats.Stats.TotalBytes - torrentWithStats.Stats.ProgressBytes;

                        // Avoid division by zero
                        if (torrentWithStats.Stats.ProgressBytes > 0)
                        {
                            torrent.Ratio = (double)torrentWithStats.Stats.UploadedBytes / torrentWithStats.Stats.ProgressBytes;
                        }
                        else
                        {
                            torrent.Ratio = 0;
                        }

                        torrent.IsFinished = torrentWithStats.Stats.Finished;
                        torrent.IsActive = torrentWithStats.Stats.State == TorrentState.Live || torrentWithStats.Stats.State == TorrentState.Initializing;
                        torrent.HasError = torrentWithStats.Stats.State == TorrentState.Error || torrentWithStats.Stats.State == TorrentState.Invalid;

                        torrent.Message = torrentWithStats.Stats.Error;

                        result.Add(torrent);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.Error(ex, "Failed to process torrent {0}", torrentWithStats.InfoHash);
                    }
                }
            }

            return result;
        }

        public async Task RemoveTorrent(string infoHash, bool removeData, RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var endpoint = removeData ? "/delete" : "/forget";
            var itemRequest = BuildRequest(settings).Resource("/torrents/" + infoHash + endpoint);
            await _httpClient.PostAsync(itemRequest.Build(), cancellationToken);
        }

        public async Task<string> AddTorrentFromUrl(string torrentUrl, RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var itemRequest = BuildRequest(settings).Resource("/torrents?overwrite=true").Post().Build();
            itemRequest.SetContent(torrentUrl);
            var httpResponse = await _httpClient.PostAsync(itemRequest, cancellationToken);

            if (httpResponse.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            var response = JsonConvert.DeserializeObject<PostTorrentResponse>(httpResponse.Content);

            if (response.Details == null)
            {
                return null;
            }

            return response.Details.InfoHash;
        }

        public async Task<string> AddTorrentFromFile(string fileName, byte[] fileContent, RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var itemRequest = BuildRequest(settings)
                .Post()
                .Resource("/torrents?overwrite=true")
                .Build();
            itemRequest.SetContent(fileContent);
            var httpResponse = await _httpClient.PostAsync(itemRequest, cancellationToken);

            if (httpResponse.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            var response = JsonConvert.DeserializeObject<PostTorrentResponse>(httpResponse.Content);

            if (response.Details == null)
            {
                return null;
            }

            return response.Details.InfoHash;
        }

        public Task SetTorrentLabel(string hash, string label, RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            _logger.Warn("Torrent labels currently unsupported by RQBit");

            return Task.CompletedTask;
        }

        public async Task<bool> HasHashTorrent(string hash, RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var result = true;
            var rqBitTorrentResponse = await GetTorrent(hash, settings, cancellationToken);
            if (rqBitTorrentResponse == null || rqBitTorrentResponse.InfoHash.IsNullOrWhiteSpace())
            {
                result = false;
            }

            return result;
        }

        private async Task<TorrentResponse> GetTorrent(string infoHash, RQbitSettings settings, CancellationToken cancellationToken = default)
        {
            var itemRequest = BuildRequest(settings).Resource("/torrents/" + infoHash);
            var itemResponse = await _httpClient.GetAsync(itemRequest.Build(), cancellationToken);

            if (itemResponse.StatusCode != HttpStatusCode.OK)
            {
                return null;
            }

            return JsonConvert.DeserializeObject<TorrentResponse>(itemResponse.Content);
        }

        private HttpRequestBuilder BuildRequest(RQbitSettings settings)
        {
            var requestBuilder = new HttpRequestBuilder(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase)
            {
                LogResponseContent = true,
            };

            return requestBuilder;
        }
    }
}
