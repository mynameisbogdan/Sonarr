using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Clients.DownloadStation.Responses;

namespace NzbDrone.Core.Download.Clients.DownloadStation.Proxies
{
    public class DownloadStationTaskProxyV1 : DiskStationProxyBase, IDownloadStationTaskProxy
    {
        public DownloadStationTaskProxyV1(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
            : base(DiskStationApi.DownloadStationTask, "SYNO.DownloadStation.Task", httpClient, cacheManager, logger)
        {
        }

        public async Task<bool> IsApiSupported(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            return await GetApiInfo(settings, cancellationToken) != null;
        }

        public async Task AddTaskFromData(byte[] data, string filename, string downloadDirectory, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "create", 2, HttpMethod.Post, cancellationToken);

            if (downloadDirectory.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddFormParameter("destination", downloadDirectory);
            }

            requestBuilder.AddFormUpload("file", filename, data);

            var response = await ProcessRequest<object>(requestBuilder, $"add task from data {filename}", settings, cancellationToken);
        }

        public async Task AddTaskFromUrl(string url, string downloadDirectory, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "create", 3, cancellationToken: cancellationToken);
            requestBuilder.AddQueryParam("uri", url);

            if (downloadDirectory.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddQueryParam("destination", downloadDirectory);
            }

            var response = await ProcessRequest<object>(requestBuilder, $"add task from url {url}", settings, cancellationToken);
        }

        public async Task<List<DownloadStationTask>> GetTasks(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                var requestBuilder = await BuildRequest(settings, "list", 1, cancellationToken: cancellationToken);
                requestBuilder.AddQueryParam("additional", "detail,transfer");

                var response = await ProcessRequest<DownloadStationTaskInfoResponse>(requestBuilder, "get tasks", settings, cancellationToken);

                return response.Data.Tasks;
            }
            catch (DownloadClientException e)
            {
                _logger.Error(e);
                return [];
            }
        }

        public async Task RemoveTask(string downloadId, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "delete", 1, cancellationToken: cancellationToken);
            requestBuilder.AddQueryParam("id", downloadId);
            requestBuilder.AddQueryParam("force_complete", false);

            var response = await ProcessRequest<object>(requestBuilder, $"remove item {downloadId}", settings, cancellationToken);
        }
    }
}
