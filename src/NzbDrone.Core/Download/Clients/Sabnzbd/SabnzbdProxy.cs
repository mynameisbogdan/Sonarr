using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download.Clients.Sabnzbd.Responses;

namespace NzbDrone.Core.Download.Clients.Sabnzbd
{
    public interface ISabnzbdProxy
    {
        string GetBaseUrl(SabnzbdSettings settings, string relativePath = null);
        Task<SabnzbdAddResponse> DownloadNzb(byte[] nzbData, string filename, string category, int priority, SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task RemoveFromQueue(string id, bool deleteData, SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task RemoveFromHistory(string id, bool deleteData, bool deletePermanently, SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task<string> GetVersion(SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task<SabnzbdConfig> GetConfig(SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task<SabnzbdFullStatus> GetFullStatus(SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task<SabnzbdQueue> GetQueue(int start, int limit, SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task<SabnzbdHistory> GetHistory(int start, int limit, SabnzbdSettings settings, CancellationToken cancellationToken = default);
        Task<string> RetryDownload(string id, SabnzbdSettings settings, CancellationToken cancellationToken = default);
    }

    public class SabnzbdProxy : ISabnzbdProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public SabnzbdProxy(IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public string GetBaseUrl(SabnzbdSettings settings, string relativePath = null)
        {
            var baseUrl = HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase);
            baseUrl = HttpUri.CombinePath(baseUrl, relativePath);

            return baseUrl;
        }

        public async Task<SabnzbdAddResponse> DownloadNzb(byte[] nzbData, string filename, string category, int priority, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("addfile", settings).Post();

            request.AddQueryParam("cat", settings.TvCategory);
            request.AddQueryParam("priority", priority);

            request.AddFormUpload("name", filename, nzbData, "application/x-nzb");

            if (!Json.TryDeserialize<SabnzbdAddResponse>(await ProcessRequest(request, settings, cancellationToken), out var response))
            {
                response = new SabnzbdAddResponse();
                response.Status = true;
            }

            return response;
        }

        public async Task RemoveFromQueue(string id, bool deleteData, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("queue", settings);
            request.AddQueryParam("name", "delete");
            request.AddQueryParam("del_files", deleteData ? 1 : 0);
            request.AddQueryParam("value", id);

            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task RemoveFromHistory(string id, bool deleteData, bool deletePermanently, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("history", settings);
            request.AddQueryParam("name", "delete");
            request.AddQueryParam("del_files", deleteData ? 1 : 0);
            request.AddQueryParam("value", id);
            request.AddQueryParam("archive", deletePermanently ? 0 : 1);

            await ProcessRequest(request, settings, cancellationToken);
        }

        public async Task<string> GetVersion(SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("version", settings);

            if (!Json.TryDeserialize<SabnzbdVersionResponse>(await ProcessRequest(request, settings, cancellationToken), out var response))
            {
                response = new SabnzbdVersionResponse();
            }

            return response.Version;
        }

        public async Task<SabnzbdConfig> GetConfig(SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("get_config", settings);

            var response = Json.Deserialize<SabnzbdConfigResponse>(await ProcessRequest(request, settings, cancellationToken));

            return response.Config;
        }

        public async Task<SabnzbdFullStatus> GetFullStatus(SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("fullstatus", settings);
            request.AddQueryParam("skip_dashboard", "1");

            var response = Json.Deserialize<SabnzbdFullStatusResponse>(await ProcessRequest(request, settings, cancellationToken));

            return response.Status;
        }

        public async Task<SabnzbdQueue> GetQueue(int start, int limit, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("queue", settings);
            request.AddQueryParam("start", start);
            request.AddQueryParam("limit", limit);

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddQueryParam("category", settings.TvCategory);
            }

            var response = await ProcessRequest<SabnzbdQueueResponse>(request, settings, cancellationToken);

            return response.Queue;
        }

        public async Task<SabnzbdHistory> GetHistory(int start, int limit, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("history", settings);
            request.AddQueryParam("start", start);
            request.AddQueryParam("limit", limit);

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                request.AddQueryParam("category", settings.TvCategory);
            }

            var response = await ProcessRequest<SabnzbdHistoryResponse>(request, settings, cancellationToken);

            return response.History;
        }

        public async Task<string> RetryDownload(string id, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest("retry", settings);
            request.AddQueryParam("value", id);

            if (!Json.TryDeserialize<SabnzbdRetryResponse>(await ProcessRequest(request, settings, cancellationToken), out var response))
            {
                response = new SabnzbdRetryResponse();
                response.Status = true;
            }

            return response.Id;
        }

        private HttpRequestBuilder BuildRequest(string mode, SabnzbdSettings settings)
        {
            var baseUrl = GetBaseUrl(settings, "api");

            var requestBuilder = new HttpRequestBuilder(baseUrl)
                .Accept(HttpAccept.Json)
                .AddQueryParam("mode", mode);

            requestBuilder.LogResponseContent = true;

            if (settings.ApiKey.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddSuffixQueryParam("apikey", settings.ApiKey);
            }
            else
            {
                requestBuilder.AddSuffixQueryParam("ma_username", settings.Username);
                requestBuilder.AddSuffixQueryParam("ma_password", settings.Password);
            }

            requestBuilder.AddSuffixQueryParam("output", "json");

            return requestBuilder;
        }

        private async Task<string> ProcessRequest(HttpRequestBuilder requestBuilder, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(requestBuilder, settings, cancellationToken);

            CheckForError(response);

            return response.Content;
        }

        private async Task<T> ProcessRequest<T>(HttpRequestBuilder requestBuilder, SabnzbdSettings settings, CancellationToken cancellationToken = default)
            where T : SabnzbdJsonError, new()
        {
            var response = await ExecuteRequest(requestBuilder, settings, cancellationToken);

            T result;

            try
            {
                result = new HttpResponse<T>(response).Resource;
            }
            catch (JsonException)
            {
                CheckForError(response);
                throw;
            }

            if (result.Failed)
            {
                throw new DownloadClientException("Error response received from SABnzbd: {0}", result.Error);
            }

            return result;
        }

        private async Task<HttpResponse> ExecuteRequest(HttpRequestBuilder requestBuilder, SabnzbdSettings settings, CancellationToken cancellationToken = default)
        {
            var httpRequest = requestBuilder.Build();

            HttpResponse response;

            _logger.Debug("Url: {0}", httpRequest.Url);

            try
            {
                response = await _httpClient.ExecuteAsync(httpRequest, cancellationToken);
            }
            catch (HttpException ex)
            {
                throw new DownloadClientException("Unable to connect to SABnzbd, {0}", ex, ex.Message);
            }
            catch (HttpRequestException ex)
            {
                throw new DownloadClientUnavailableException("Unable to connect to SABnzbd, {0}", ex, ex.Message);
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to SABnzbd, certificate validation failed.", ex);
                }

                throw new DownloadClientUnavailableException("Unable to connect to SABnzbd, {0}", ex, ex.Message);
            }

            return response;
        }

        private void CheckForError(HttpResponse response)
        {
            if (!Json.TryDeserialize<SabnzbdJsonError>(response.Content, out var result))
            {
                // Handle plain text responses from SAB
                result = new SabnzbdJsonError();

                if (response.Content.StartsWith("error", StringComparison.InvariantCultureIgnoreCase))
                {
                    result.Status = "false";
                    result.Error = response.Content.Replace("error: ", "");
                }
                else
                {
                    result.Status = "true";
                }

                result.Error = response.Content.Replace("error: ", "");
            }

            if (result.Failed)
            {
                throw new DownloadClientException("Error response received from SABnzbd: {0}", result.Error);
            }
        }
    }
}
