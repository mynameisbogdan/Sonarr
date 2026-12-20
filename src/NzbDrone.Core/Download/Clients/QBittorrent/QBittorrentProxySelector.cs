using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;

namespace NzbDrone.Core.Download.Clients.QBittorrent
{
    public interface IQBittorrentProxy
    {
        Task<bool> IsApiSupported(QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<Version> GetApiVersion(QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<string> GetVersion(QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<QBittorrentPreferences> GetConfig(QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<List<QBittorrentTorrent>> GetTorrents(QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<bool> IsTorrentLoaded(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<QBittorrentTorrentProperties> GetTorrentProperties(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<List<QBittorrentTorrentFile>> GetTorrentFiles(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default);

        Task AddTorrentFromUrl(string torrentUrl, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentFromFile(string fileName, byte[] fileContent, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default);

        Task RemoveTorrent(string hash, bool removeData, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentLabel(string hash, string label, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task AddLabel(string label, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task<Dictionary<string, QBittorrentLabel>> GetLabels(QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentSeedingConfiguration(string hash, TorrentSeedConfiguration seedConfiguration, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task MoveTorrentToTopInQueue(string hash, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetForceStart(string hash, bool enabled, QBittorrentSettings settings, CancellationToken cancellationToken = default);
        Task AddTags(string hash, IEnumerable<string> tags, QBittorrentSettings settings, CancellationToken cancellationToken = default);
    }

    public interface IQBittorrentProxySelector
    {
        Task<IQBittorrentProxy> GetProxy(QBittorrentSettings settings, bool force = false, CancellationToken cancellationToken = default);
        Task<Version> GetApiVersion(QBittorrentSettings settings, bool force = false, CancellationToken cancellationToken = default);
    }

    public class QBittorrentProxySelector : IQBittorrentProxySelector
    {
        private readonly ICached<Tuple<IQBittorrentProxy, Version>> _proxyCache;
        private readonly Logger _logger;

        private readonly IQBittorrentProxy _proxyV1;
        private readonly IQBittorrentProxy _proxyV2;

        public  QBittorrentProxySelector(QBittorrentProxyV1 proxyV1,
                                         QBittorrentProxyV2 proxyV2,
                                         ICacheManager cacheManager,
                                         Logger logger)
        {
            _proxyCache = cacheManager.GetCache<Tuple<IQBittorrentProxy, Version>>(GetType());
            _logger = logger;

            _proxyV1 = proxyV1;
            _proxyV2 = proxyV2;
        }

        public async Task<IQBittorrentProxy> GetProxy(QBittorrentSettings settings, bool force, CancellationToken cancellationToken = default)
        {
            return (await GetProxyCache(settings, force, cancellationToken)).Item1;
        }

        public async Task<Version> GetApiVersion(QBittorrentSettings settings, bool force, CancellationToken cancellationToken = default)
        {
            return (await GetProxyCache(settings, force, cancellationToken)).Item2;
        }

        private async Task<Tuple<IQBittorrentProxy, Version>> GetProxyCache(QBittorrentSettings settings, bool force, CancellationToken cancellationToken = default)
        {
            var proxyKey = $"{settings.Host}_{settings.Port}";

            if (force)
            {
                _proxyCache.Remove(proxyKey);
            }

            return await _proxyCache.GetAsync(proxyKey, token => FetchProxy(settings, token), TimeSpan.FromMinutes(10.0), cancellationToken);
        }

        private async Task<Tuple<IQBittorrentProxy, Version>> FetchProxy(QBittorrentSettings settings, CancellationToken cancellationToken = default)
        {
            if (await _proxyV2.IsApiSupported(settings, cancellationToken))
            {
                _logger.Trace("Using qbitTorrent API v2");
                return Tuple.Create(_proxyV2, await _proxyV2.GetApiVersion(settings, cancellationToken));
            }

            if (await _proxyV1.IsApiSupported(settings, cancellationToken))
            {
                _logger.Trace("Using qbitTorrent API v1");
                return Tuple.Create(_proxyV1, await _proxyV1.GetApiVersion(settings, cancellationToken));
            }

            throw new DownloadClientException("Unable to determine qBittorrent API version");
        }
    }
}
