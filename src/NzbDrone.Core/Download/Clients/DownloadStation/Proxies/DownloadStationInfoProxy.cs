using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;

namespace NzbDrone.Core.Download.Clients.DownloadStation.Proxies
{
    public interface IDownloadStationInfoProxy : IDiskStationProxy
    {
        Task<Dictionary<string, object>> GetConfig(DownloadStationSettings settings, CancellationToken cancellationToken = default);
    }

    public class DownloadStationInfoProxy : DiskStationProxyBase, IDownloadStationInfoProxy
    {
        public DownloadStationInfoProxy(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
            : base(DiskStationApi.DownloadStationInfo, "SYNO.DownloadStation.Info", httpClient, cacheManager, logger)
        {
        }

        public async Task<Dictionary<string, object>> GetConfig(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "getConfig", 1, cancellationToken: cancellationToken);

            var response = await ProcessRequest<Dictionary<string, object>>(requestBuilder, "get config", settings, cancellationToken);

            return response.Data;
        }
    }
}
