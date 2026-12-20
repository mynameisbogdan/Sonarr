using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.Download.Clients.Flood.Types;

namespace NzbDrone.Core.Download.Clients.Flood
{
    public interface IFloodProxy
    {
        Task AuthVerify(FloodSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentByUrl(string url, IEnumerable<string> tags, FloodSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentByFile(string file, IEnumerable<string> tags, FloodSettings settings, CancellationToken cancellationToken = default);
        Task DeleteTorrent(string hash, bool deleteData, FloodSettings settings, CancellationToken cancellationToken = default);
        Task<Dictionary<string, Torrent>> GetTorrents(FloodSettings settings, CancellationToken cancellationToken = default);
        Task<List<string>> GetTorrentContentPaths(string hash, FloodSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentsTags(string hash, IEnumerable<string> tags, FloodSettings settings, CancellationToken cancellationToken = default);
        Task<FloodClientSettings> GetClientSettings(FloodSettings settings, CancellationToken cancellationToken = default);
    }

    public class FloodProxy : IFloodProxy
    {
        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;
        private readonly ICached<Dictionary<string, string>> _authCookieCache;

        public FloodProxy(IHttpClient httpClient, ICacheManager cacheManager, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
            _authCookieCache = cacheManager.GetCache<Dictionary<string, string>>(GetType(), "authCookies");
        }

        private string BuildUrl(FloodSettings settings)
        {
            return $"{(settings.UseSsl ? "https://" : "http://")}{settings.Host.ToUrlHost()}:{settings.Port}/{settings.UrlBase}";
        }

        private string BuildCachedCookieKey(FloodSettings settings)
        {
            return $"{BuildUrl(settings)}:{settings.Username}";
        }

        private async Task<HttpRequestBuilder> BuildRequest(FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var requestBuilder = new HttpRequestBuilder(HttpUri.CombinePath(BuildUrl(settings), "/api"))
            {
                LogResponseContent = true,
                NetworkCredential = new NetworkCredential(settings.Username, settings.Password)
            };

            requestBuilder.Headers.ContentType = "application/json";
            requestBuilder.SetCookies(await AuthAuthenticate(requestBuilder, settings, cancellationToken: cancellationToken));

            return requestBuilder;
        }

        private async Task<HttpResponse> HandleRequest(HttpRequest request, FloodSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _httpClient.ExecuteAsync(request, cancellationToken);
            }
            catch (HttpException ex)
            {
                if (ex.Response.StatusCode == HttpStatusCode.Forbidden ||
                    ex.Response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    _authCookieCache.Remove(BuildCachedCookieKey(settings));
                    throw new DownloadClientAuthenticationException("Failed to authenticate with Flood.");
                }

                throw new DownloadClientException("Unable to connect to Flood, please check your settings");
            }
            catch
            {
                throw new DownloadClientException("Unable to connect to Flood, please check your settings");
            }
        }

        private async Task<Dictionary<string, string>> AuthAuthenticate(HttpRequestBuilder requestBuilder, FloodSettings settings, bool force = false, CancellationToken cancellationToken = default)
        {
            var cachedCookies = _authCookieCache.Find(BuildCachedCookieKey(settings));

            if (cachedCookies == null || force)
            {
                var authenticateRequest = requestBuilder.Resource("/auth/authenticate").Post().Build();

                var body = new Dictionary<string, object>
                {
                    { "username", settings.Username },
                    { "password", settings.Password }
                };
                authenticateRequest.SetContent(body.ToJson());

                var response = await HandleRequest(authenticateRequest, settings, cancellationToken);
                cachedCookies = response.GetCookies();
                _authCookieCache.Set(BuildCachedCookieKey(settings), cachedCookies);
            }

            return cachedCookies;
        }

        public async Task AuthVerify(FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var verifyRequest = (await BuildRequest(settings, cancellationToken)).Resource("/auth/verify").Build();

            verifyRequest.Method = HttpMethod.Get;

            await HandleRequest(verifyRequest, settings, cancellationToken);
        }

        public async Task AddTorrentByFile(string file, IEnumerable<string> tags, FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var addRequest = (await BuildRequest(settings, cancellationToken)).Resource("/torrents/add-files").Post().Build();

            var body = new Dictionary<string, object>
            {
                { "files", new List<string> { file } },
                { "tags", tags.ToList() }
            };

            if (settings.Destination != null)
            {
                body.Add("destination", settings.Destination);
            }

            if (settings.StartOnAdd)
            {
                body.Add("start", true);
            }

            addRequest.SetContent(body.ToJson());

            await HandleRequest(addRequest, settings, cancellationToken);
        }

        public async Task AddTorrentByUrl(string url, IEnumerable<string> tags, FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var addRequest = (await BuildRequest(settings, cancellationToken)).Resource("/torrents/add-urls").Post().Build();

            var body = new Dictionary<string, object>
            {
                { "urls", new List<string> { url } },
                { "tags", tags.ToList() }
            };

            if (settings.Destination != null)
            {
                body.Add("destination", settings.Destination);
            }

            if (settings.StartOnAdd)
            {
                body.Add("start", true);
            }

            addRequest.SetContent(body.ToJson());

            await HandleRequest(addRequest, settings, cancellationToken);
        }

        public async Task DeleteTorrent(string hash, bool deleteData, FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var deleteRequest = (await BuildRequest(settings, cancellationToken)).Resource("/torrents/delete").Post().Build();

            var body = new Dictionary<string, object>
            {
                { "hashes", new List<string> { hash } },
                { "deleteData", deleteData }
            };
            deleteRequest.SetContent(body.ToJson());

            await HandleRequest(deleteRequest, settings, cancellationToken);
        }

        public async Task<Dictionary<string, Torrent>> GetTorrents(FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var getTorrentsRequest = (await BuildRequest(settings, cancellationToken)).Resource("/torrents").Build();
            getTorrentsRequest.Method = HttpMethod.Get;

            var response = await HandleRequest(getTorrentsRequest, settings, cancellationToken);

            return Json.Deserialize<TorrentListSummary>(response.Content).Torrents;
        }

        public async Task<List<string>> GetTorrentContentPaths(string hash, FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var contentsRequest = (await BuildRequest(settings, cancellationToken)).Resource($"/torrents/{hash}/contents").Build();
            contentsRequest.Method = HttpMethod.Get;

            var response = await HandleRequest(contentsRequest, settings, cancellationToken);

            return Json.Deserialize<List<TorrentContent>>(response.Content).ConvertAll(content => content.Path);
        }

        public async Task SetTorrentsTags(string hash, IEnumerable<string> tags, FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var tagsRequest = (await BuildRequest(settings, cancellationToken)).Resource("/torrents/tags").Build();

            tagsRequest.Method = HttpMethod.Patch;

            var body = new Dictionary<string, object>
            {
                { "hashes", new List<string> { hash } },
                { "tags", tags.ToList() }
            };
            tagsRequest.SetContent(body.ToJson());

            await HandleRequest(tagsRequest, settings, cancellationToken);
        }

        public async Task<FloodClientSettings> GetClientSettings(FloodSettings settings, CancellationToken cancellationToken = default)
        {
            var contentsRequest = (await BuildRequest(settings, cancellationToken)).Resource($"/client/settings").Build();
            contentsRequest.Method = HttpMethod.Get;

            var response = await HandleRequest(contentsRequest, settings, cancellationToken);

            return Json.Deserialize<FloodClientSettings>(response.Content);
        }
    }
}
