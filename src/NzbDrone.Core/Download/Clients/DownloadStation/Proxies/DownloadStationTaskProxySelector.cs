using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;

namespace NzbDrone.Core.Download.Clients.DownloadStation.Proxies
{
    public interface IDownloadStationTaskProxy : IDiskStationProxy
    {
        Task<bool> IsApiSupported(DownloadStationSettings settings, CancellationToken cancellationToken = default);
        Task<List<DownloadStationTask>> GetTasks(DownloadStationSettings settings, CancellationToken cancellationToken = default);
        Task RemoveTask(string downloadId, DownloadStationSettings settings, CancellationToken cancellationToken = default);
        Task AddTaskFromUrl(string url, string downloadDirectory, DownloadStationSettings settings, CancellationToken cancellationToken = default);
        Task AddTaskFromData(byte[] data, string filename, string downloadDirectory, DownloadStationSettings settings, CancellationToken cancellationToken = default);
    }

    public interface IDownloadStationTaskProxySelector
    {
        Task<IDownloadStationTaskProxy> GetProxy(DownloadStationSettings settings, CancellationToken cancellationToken = default);
    }

    public class DownloadStationTaskProxySelector : IDownloadStationTaskProxySelector
    {
        private readonly ICached<IDownloadStationTaskProxy> _proxyCache;
        private readonly Logger _logger;

        private readonly IDownloadStationTaskProxy _proxyV1;
        private readonly IDownloadStationTaskProxy _proxyV2;

        public DownloadStationTaskProxySelector(DownloadStationTaskProxyV1 proxyV1, DownloadStationTaskProxyV2 proxyV2, ICacheManager cacheManager, Logger logger)
        {
            _proxyCache = cacheManager.GetCache<IDownloadStationTaskProxy>(GetType(), "taskProxy");
            _logger = logger;

            _proxyV1 = proxyV1;
            _proxyV2 = proxyV2;
        }

        public async Task<IDownloadStationTaskProxy> GetProxy(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            return await GetProxyCache(settings, cancellationToken);
        }

        private async Task<IDownloadStationTaskProxy> GetProxyCache(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var propKey = $"{settings.Host}_{settings.Port}";

            return await _proxyCache.GetAsync(propKey, token => FetchProxy(settings, token), TimeSpan.FromMinutes(10.0), cancellationToken);
        }

        private async Task<IDownloadStationTaskProxy> FetchProxy(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            if (await _proxyV2.IsApiSupported(settings, cancellationToken))
            {
                _logger.Trace("Using DownloadStation Task API v2");
                return _proxyV2;
            }

            if (await _proxyV1.IsApiSupported(settings, cancellationToken))
            {
                _logger.Trace("Using DownloadStation Task API v1");
                return _proxyV1;
            }

            throw new DownloadClientException("Unable to determine DownloadStations Task API version");
        }
    }
}
