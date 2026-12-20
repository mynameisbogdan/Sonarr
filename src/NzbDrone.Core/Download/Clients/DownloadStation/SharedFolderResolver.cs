using System;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Download.Clients.DownloadStation.Proxies;

namespace NzbDrone.Core.Download.Clients.DownloadStation
{
    public interface ISharedFolderResolver
    {
        Task<OsPath> RemapToFullPath(OsPath sharedFolderPath, DownloadStationSettings settings, string serialNumber, CancellationToken cancellationToken = default);
    }

    public class SharedFolderResolver : ISharedFolderResolver
    {
        private readonly IFileStationProxy _proxy;
        private readonly ILogger _logger;

        private ICached<SharedFolderMapping> _cache;

        public SharedFolderResolver(ICacheManager cacheManager,
                                    IFileStationProxy proxy,
                                    Logger logger)
        {
            _proxy = proxy;
            _cache = cacheManager.GetCache<SharedFolderMapping>(GetType());
            _logger = logger;
        }

        private async Task<SharedFolderMapping> GetPhysicalPath(OsPath sharedFolder, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _proxy.GetSharedFolderMapping(sharedFolder.FullPath, settings, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warn(ex, "Failed to get shared folder {0} from Disk Station {1}:{2}", sharedFolder, settings.Host, settings.Port);

                throw;
            }
        }

        public async Task<OsPath> RemapToFullPath(OsPath sharedFolderPath, DownloadStationSettings settings, string serialNumber, CancellationToken cancellationToken = default)
        {
            var index = sharedFolderPath.FullPath.IndexOf('/', 1);
            var sharedFolder = index == -1 ? sharedFolderPath : new OsPath(sharedFolderPath.FullPath.Substring(0, index));

            var mapping = await _cache.GetAsync($"{serialNumber}:{sharedFolder}", token => GetPhysicalPath(sharedFolder, settings, token), TimeSpan.FromHours(1), cancellationToken);

            var fullPath = mapping.PhysicalPath + (sharedFolderPath - mapping.SharedFolder);

            return fullPath;
        }
    }
}
