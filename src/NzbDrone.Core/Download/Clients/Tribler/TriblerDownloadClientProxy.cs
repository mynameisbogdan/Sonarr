using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Indexers.Tribler;

namespace NzbDrone.Core.Download.Clients.Tribler
{
    public interface ITriblerDownloadClientProxy
    {
        Task<List<Download>> GetDownloads(TriblerDownloadSettings settings, CancellationToken cancellationToken = default);
        Task<List<File>> GetDownloadFiles(TriblerDownloadSettings settings, Download downloadItem, CancellationToken cancellationToken = default);
        Task<TriblerSettingsResponse> GetConfig(TriblerDownloadSettings settings, CancellationToken cancellationToken = default);
        Task RemoveDownload(TriblerDownloadSettings settings, DownloadClientItem item, bool deleteData, CancellationToken cancellationToken = default);
        Task<string> AddFromMagnetLink(TriblerDownloadSettings settings, AddDownloadRequest downloadRequest, CancellationToken cancellationToken = default);
    }

    public class TriblerDownloadClientProxy : ITriblerDownloadClientProxy
    {
        protected readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public TriblerDownloadClientProxy(IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        private HttpRequestBuilder GetRequestBuilder(TriblerDownloadSettings settings, string relativePath = null)
        {
            var baseUrl = HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase);
            baseUrl = HttpUri.CombinePath(baseUrl, relativePath);

            var requestBuilder = new HttpRequestBuilder(baseUrl)
                .Accept(HttpAccept.Json);

            requestBuilder.Headers.Add("X-Api-Key", settings.ApiKey);
            requestBuilder.LogResponseContent = true;

            return requestBuilder;
        }

        private async Task<T> ProcessRequest<T>(HttpRequestBuilder requestBuilder, CancellationToken cancellationToken = default)
            where T : new()
        {
            return await ProcessRequest<T>(requestBuilder.Build(), cancellationToken);
        }

        private async Task<T> ProcessRequest<T>(HttpRequest requestBuilder, CancellationToken cancellationToken = default)
            where T : new()
        {
            var httpRequest = requestBuilder;

            _logger.Debug("Url: {0}", httpRequest.Url);

            try
            {
                var response = await _httpClient.ExecuteAsync(httpRequest, cancellationToken);
                return Json.Deserialize<T>(response.Content);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    throw new DownloadClientAuthenticationException("Unauthorized - AuthToken is invalid", ex);
                }

                throw new DownloadClientUnavailableException("Unable to connect to Tribler. Status Code: {0}", ex.Response.StatusCode, ex);
            }
        }

        public async Task<TriblerSettingsResponse> GetConfig(TriblerDownloadSettings settings, CancellationToken cancellationToken = default)
        {
            var configRequest = GetRequestBuilder(settings, "api/settings");
            return await ProcessRequest<TriblerSettingsResponse>(configRequest, cancellationToken);
        }

        public async Task<List<File>> GetDownloadFiles(TriblerDownloadSettings settings, Download downloadItem, CancellationToken cancellationToken = default)
        {
            var filesRequest = GetRequestBuilder(settings, "api/downloads/" + downloadItem.Infohash + "/files");
            var response = await ProcessRequest<GetFilesResponse>(filesRequest, cancellationToken);
            return response.Files;
        }

        public async Task<List<Download>> GetDownloads(TriblerDownloadSettings settings, CancellationToken cancellationToken = default)
        {
            var downloadRequest = GetRequestBuilder(settings, "api/downloads");
            var downloads = await ProcessRequest<DownloadsResponse>(downloadRequest, cancellationToken);
            return downloads.Downloads;
        }

        public async Task RemoveDownload(TriblerDownloadSettings settings, DownloadClientItem item, bool deleteData, CancellationToken cancellationToken = default)
        {
            var deleteDownloadRequestObject = new RemoveDownloadRequest
            {
                RemoveData = deleteData
            };

            var deleteRequestBuilder = GetRequestBuilder(settings, "api/downloads/" + item.DownloadId.ToLower());
            deleteRequestBuilder.Method = HttpMethod.Delete;

            var deleteRequest = deleteRequestBuilder.Build();
            deleteRequest.SetContent(Json.ToJson(deleteDownloadRequestObject));

            await ProcessRequest<DeleteDownloadResponse>(deleteRequest, cancellationToken);
        }

        public async Task<string> AddFromMagnetLink(TriblerDownloadSettings settings, AddDownloadRequest downloadRequest, CancellationToken cancellationToken = default)
        {
            var addDownloadRequestBuilder = GetRequestBuilder(settings, "api/downloads");
            addDownloadRequestBuilder.Method = HttpMethod.Put;

            var addDownloadRequest = addDownloadRequestBuilder.Build();
            addDownloadRequest.SetContent(Json.ToJson(downloadRequest));

            var response = await ProcessRequest<AddDownloadResponse>(addDownloadRequest, cancellationToken);
            return response.Infohash;
        }
    }
}
