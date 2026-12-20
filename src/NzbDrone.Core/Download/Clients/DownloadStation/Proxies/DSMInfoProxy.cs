using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Clients.DownloadStation.Responses;

namespace NzbDrone.Core.Download.Clients.DownloadStation.Proxies
{
    public interface IDSMInfoProxy
    {
        Task<string> GetSerialNumber(DownloadStationSettings settings, CancellationToken cancellationToken = default);
    }

    public class DSMInfoProxy : DiskStationProxyBase, IDSMInfoProxy
    {
        public DSMInfoProxy(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
            : base(DiskStationApi.DSMInfo, "SYNO.DSM.Info", httpClient, cacheManager, logger)
        {
        }

        public async Task<string> GetSerialNumber(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var info = await GetApiInfo(settings, cancellationToken);

            var requestBuilder = await BuildRequest(settings, "getinfo", info.MinVersion, cancellationToken: cancellationToken);

            var response = await ProcessRequest<DSMInfoResponse>(requestBuilder, "get serial number", settings, cancellationToken);

            return response.Data.SerialNumber;
        }
    }
}
