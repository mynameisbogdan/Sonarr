using System;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Crypto;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Download.Clients.DownloadStation.Proxies;

namespace NzbDrone.Core.Download.Clients.DownloadStation
{
    public interface ISerialNumberProvider
    {
        Task<string> GetSerialNumber(DownloadStationSettings settings, CancellationToken cancellationToken = default);
    }

    public class SerialNumberProvider : ISerialNumberProvider
    {
        private readonly IDSMInfoProxy _proxy;
        private readonly ILogger _logger;

        private ICached<string> _cache;

        public SerialNumberProvider(ICacheManager cacheManager,
                                    IDSMInfoProxy proxy,
                                    Logger logger)
        {
            _proxy = proxy;
            _cache = cacheManager.GetCache<string>(GetType());
            _logger = logger;
        }

        public async Task<string> GetSerialNumber(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _cache.GetAsync(settings.Host, token => GetHashedSerialNumber(settings, token), TimeSpan.FromMinutes(5), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warn(ex, "Could not get the serial number from Download Station {0}:{1}", settings.Host, settings.Port);
                throw;
            }
        }

        private async Task<string> GetHashedSerialNumber(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var serialNumber = await _proxy.GetSerialNumber(settings, cancellationToken);
            return HashConverter.GetHash(serialNumber).ToHexString();
        }
    }
}
