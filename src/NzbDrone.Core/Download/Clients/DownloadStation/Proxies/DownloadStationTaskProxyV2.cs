using System.Collections.Generic;
using System.Linq;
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
    public class DownloadStationTaskProxyV2 : DiskStationProxyBase, IDownloadStationTaskProxy
    {
        public DownloadStationTaskProxyV2(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
            : base(DiskStationApi.DownloadStation2Task, "SYNO.DownloadStation2.Task", httpClient, cacheManager, logger)
        {
        }

        public async Task<bool> IsApiSupported(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            return await GetApiInfo(settings, cancellationToken) != null;
        }

        public async Task AddTaskFromData(byte[] data, string filename, string downloadDirectory, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "create", 2, HttpMethod.Post, cancellationToken);

            requestBuilder.AddFormParameter("type", "\"file\"");
            requestBuilder.AddFormParameter("file", "[\"fileData\"]");
            requestBuilder.AddFormParameter("create_list", "false");

            if (downloadDirectory.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddFormParameter("destination", $"\"{downloadDirectory}\"");
            }

            requestBuilder.AddFormUpload("fileData", filename, data);

            await ProcessRequest<object>(requestBuilder, $"add task from data {filename}", settings, cancellationToken);
        }

        public async Task AddTaskFromUrl(string url, string downloadDirectory, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "create", 2, cancellationToken: cancellationToken);

            requestBuilder.AddQueryParam("type", "url");
            requestBuilder.AddQueryParam("url", url);
            requestBuilder.AddQueryParam("create_list", "false");

            if (downloadDirectory.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddQueryParam("destination", downloadDirectory);
            }

            await ProcessRequest<object>(requestBuilder, $"add task from url {url}", settings, cancellationToken);
        }

        public async Task<List<DownloadStationTask>> GetTasks(DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                var result = new List<DownloadStationTask>();

                var requestBuilder = await BuildRequest(settings, "list", 1, cancellationToken: cancellationToken);
                requestBuilder.AddQueryParam("additional", "detail");

                var response = await ProcessRequest<DownloadStation2TaskInfoResponse>(requestBuilder, "get tasks with additional detail", settings, cancellationToken);

                if (response.Success && response.Data.Total > 0)
                {
                    requestBuilder.AddQueryParam("additional", "transfer");
                    var responseTransfer = await ProcessRequest<DownloadStation2TaskInfoResponse>(requestBuilder, "get tasks with additional transfer", settings, cancellationToken);

                    if (responseTransfer.Success)
                    {
                        foreach (var task in response.Data.Task)
                        {
                            var taskTransfer = responseTransfer.Data.Task.Where(t => t.Id == task.Id).First();

                            var combinedTask = new DownloadStationTask
                            {
                                Username = task.Username,
                                Id = task.Id,
                                Title = task.Title,
                                Size = task.Size,
                                Status = (DownloadStationTaskStatus)task.Status,
                                Type = task.Type,
                                Additional = new DownloadStationTaskAdditional
                                {
                                    Detail = task.Additional.Detail,
                                    Transfer = taskTransfer.Additional.Transfer
                                }
                            };

                            result.Add(combinedTask);
                        }
                    }
                }

                return result;
            }
            catch (DownloadClientException e)
            {
                _logger.Error(e);
                return [];
            }
        }

        public async Task RemoveTask(string downloadId, DownloadStationSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = await BuildRequest(settings, "delete", 2, cancellationToken: cancellationToken);
            requestBuilder.AddQueryParam("id", downloadId);
            requestBuilder.AddQueryParam("force_complete", "false");

            await ProcessRequest<object>(requestBuilder, $"remove item {downloadId}", settings, cancellationToken);
        }
    }
}
