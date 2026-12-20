using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download.Clients.DownloadStation.Responses;

namespace NzbDrone.Core.Download.Clients.DownloadStation.Proxies
{
    public interface IFileStationProxy : IDiskStationProxy
    {
        Task<SharedFolderMapping> GetSharedFolderMapping(string sharedFolder, DownloadStationSettings settings, CancellationToken cancellationToken = default);

        Task<FileStationListFileInfoResponse> GetInfoFileOrDirectory(string path, DownloadStationSettings settings, CancellationToken cancellationToken = default);
    }

    public class FileStationProxy : DiskStationProxyBase, IFileStationProxy
    {
        public FileStationProxy(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
            : base(DiskStationApi.FileStationList, "SYNO.FileStation.List", httpClient, cacheManager, logger)
        {
        }

        public async Task<SharedFolderMapping> GetSharedFolderMapping(string sharedFolder, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var info = await GetInfoFileOrDirectory(sharedFolder, settings, cancellationToken);

            var physicalPath = info.Additional["real_path"].ToString();

            return new SharedFolderMapping(sharedFolder, physicalPath);
        }

        public async Task<FileStationListFileInfoResponse> GetInfoFileOrDirectory(string path, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "getinfo", 2, cancellationToken: cancellationToken);
            requestBuilder.AddQueryParam("path", new[] { path }.ToJson());
            requestBuilder.AddQueryParam("additional", "[\"real_path\"]");

            var response = await ProcessRequest<FileStationListResponse>(requestBuilder, $"get info of {path}", settings, cancellationToken);

            return response.Data.Files.First();
        }
    }
}
