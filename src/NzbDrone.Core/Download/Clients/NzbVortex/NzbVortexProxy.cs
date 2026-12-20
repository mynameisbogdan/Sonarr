using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download.Clients.NzbVortex.Responses;

namespace NzbDrone.Core.Download.Clients.NzbVortex
{
    public interface INzbVortexProxy
    {
        Task<string> DownloadNzb(byte[] nzbData, string filename, int priority, NzbVortexSettings settings, CancellationToken cancellationToken = default);
        Task Remove(int id, bool deleteData, NzbVortexSettings settings, CancellationToken cancellationToken = default);
        Task<NzbVortexVersionResponse> GetVersion(NzbVortexSettings settings, CancellationToken cancellationToken = default);
        Task<NzbVortexApiVersionResponse> GetApiVersion(NzbVortexSettings settings, CancellationToken cancellationToken = default);
        Task<List<NzbVortexGroup>> GetGroups(NzbVortexSettings settings, CancellationToken cancellationToken = default);
        Task<List<NzbVortexQueueItem>> GetQueue(int doneLimit, NzbVortexSettings settings, CancellationToken cancellationToken = default);
        Task<List<NzbVortexFile>> GetFiles(int id, NzbVortexSettings settings, CancellationToken cancellationToken = default);
    }

    public class NzbVortexProxy : INzbVortexProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        private readonly ICached<string> _authSessionIdCache;

        public NzbVortexProxy(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;

            _authSessionIdCache = cacheManager.GetCache<string>(GetType(), "authCache");
        }

        public async Task<string> DownloadNzb(byte[] nzbData, string filename, int priority, NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings).Resource("nzb/add")
                                                       .Post()
                                                       .AddQueryParam("priority", priority.ToString());

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddQueryParam("groupname", settings.TvCategory);
            }

            requestBuilder.AddFormUpload("name", filename, nzbData, "application/x-nzb");

            var response = await ProcessRequest<NzbVortexAddResponse>(requestBuilder, true, settings, cancellationToken);

            return response.Id;
        }

        public async Task Remove(int id, bool deleteData, NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings).Resource(string.Format("nzb/{0}/{1}", id, deleteData ? "cancelDelete" : "cancel"));

            await ProcessRequest<NzbVortexResponseBase>(requestBuilder, true, settings, cancellationToken);
        }

        public async Task<NzbVortexVersionResponse> GetVersion(NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings).Resource("app/appversion");

            var response = await ProcessRequest<NzbVortexVersionResponse>(requestBuilder, false, settings, cancellationToken);

            return response;
        }

        public async Task<NzbVortexApiVersionResponse> GetApiVersion(NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings).Resource("app/apilevel");

            var response = await ProcessRequest<NzbVortexApiVersionResponse>(requestBuilder, false, settings, cancellationToken);

            return response;
        }

        public async Task<List<NzbVortexGroup>> GetGroups(NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var request = BuildRequest(settings).Resource("group");
            var response = await ProcessRequest<NzbVortexGroupResponse>(request, true, settings, cancellationToken);

            return response.Groups;
        }

        public async Task<List<NzbVortexQueueItem>> GetQueue(int doneLimit, NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings).Resource("nzb");

            if (settings.TvCategory.IsNotNullOrWhiteSpace())
            {
                requestBuilder.AddQueryParam("groupName", settings.TvCategory);
            }

            requestBuilder.AddQueryParam("limitDone", doneLimit.ToString());

            var response = await ProcessRequest<NzbVortexQueueResponse>(requestBuilder, true, settings, cancellationToken);

            return response.Items;
        }

        public async Task<List<NzbVortexFile>> GetFiles(int id, NzbVortexSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = BuildRequest(settings).Resource(string.Format("file/{0}", id));

            var response = await ProcessRequest<NzbVortexFilesResponse>(requestBuilder, true, settings, cancellationToken);

            return response.Files;
        }

        private HttpRequestBuilder BuildRequest(NzbVortexSettings settings)
        {
            var baseUrl = HttpRequestBuilder.BuildBaseUrl(true, settings.Host, settings.Port, settings.UrlBase);
            baseUrl = HttpUri.CombinePath(baseUrl, "api");
            var requestBuilder = new HttpRequestBuilder(baseUrl);
            requestBuilder.LogResponseContent = true;

            return requestBuilder;
        }

        private async Task<T> ProcessRequest<T>(HttpRequestBuilder requestBuilder, bool requiresAuthentication, NzbVortexSettings settings, CancellationToken cancellationToken = default)
            where T : NzbVortexResponseBase, new()
        {
            if (requiresAuthentication)
            {
                await AuthenticateClient(requestBuilder, settings, cancellationToken: cancellationToken);
            }

            HttpResponse response = null;
            try
            {
                response = await _httpClient.ExecuteAsync(requestBuilder.Build(), cancellationToken);

                var result = Json.Deserialize<T>(response.Content);

                if (result.Result == NzbVortexResultType.NotLoggedIn)
                {
                    _logger.Debug("Not logged in response received, reauthenticating and retrying");
                    await AuthenticateClient(requestBuilder, settings, true, cancellationToken);

                    response = await _httpClient.ExecuteAsync(requestBuilder.Build(), cancellationToken);

                    result = Json.Deserialize<T>(response.Content);

                    if (result.Result == NzbVortexResultType.NotLoggedIn)
                    {
                        throw new DownloadClientException("Unable to connect to remain authenticated to NzbVortex");
                    }
                }

                return result;
            }
            catch (JsonException ex)
            {
                throw new DownloadClientException("NzbVortex response could not be processed {0}: {1}", ex.Message, response.Content);
            }
            catch (HttpException ex)
            {
                throw new DownloadClientException("Unable to connect to NZBVortex, please check your settings", ex);
            }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.TrustFailure)
                {
                    throw new DownloadClientUnavailableException("Unable to connect to NZBVortex, certificate validation failed.", ex);
                }

                throw new DownloadClientUnavailableException("Unable to connect to NZBVortex, please check your settings", ex);
            }
        }

        private async Task AuthenticateClient(HttpRequestBuilder requestBuilder, NzbVortexSettings settings, bool reauthenticate = false, CancellationToken cancellationToken = default)
        {
            var authKey = string.Format("{0}:{1}", requestBuilder.BaseUrl, settings.ApiKey);

            var sessionId = _authSessionIdCache.Find(authKey);

            if (sessionId == null || reauthenticate)
            {
                _authSessionIdCache.Remove(authKey);

                var nonceRequest = BuildRequest(settings).Resource("auth/nonce").Build();
                var nonceResponse = await _httpClient.ExecuteAsync(nonceRequest, cancellationToken);

                var nonce = Json.Deserialize<NzbVortexAuthNonceResponse>(nonceResponse.Content).AuthNonce;

                var cnonce = Guid.NewGuid().ToString();

                var hashString = string.Format("{0}:{1}:{2}", nonce, cnonce, settings.ApiKey);
                var hash = Convert.ToBase64String(hashString.SHA256Hash().HexToByteArray());

                var authRequest = BuildRequest(settings).Resource("auth/login")
                                                        .AddQueryParam("nonce", nonce)
                                                        .AddQueryParam("cnonce", cnonce)
                                                        .AddQueryParam("hash", hash)
                                                        .Build();
                var authResponse = await _httpClient.ExecuteAsync(authRequest, cancellationToken);
                var authResult = Json.Deserialize<NzbVortexAuthResponse>(authResponse.Content);

                if (authResult.LoginResult == NzbVortexLoginResultType.Failed)
                {
                    throw new NzbVortexAuthenticationException("Authentication failed, check your API Key");
                }

                sessionId = authResult.SessionId;

                _authSessionIdCache.Set(authKey, sessionId);
            }

            requestBuilder.AddQueryParam("sessionid", sessionId);
        }
    }
}
