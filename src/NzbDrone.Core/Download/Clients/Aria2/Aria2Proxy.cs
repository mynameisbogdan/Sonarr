using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.XPath;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Extensions;

namespace NzbDrone.Core.Download.Clients.Aria2
{
    public interface IAria2Proxy
    {
        Task<string> GetVersion(Aria2Settings settings, CancellationToken cancellationToken = default);
        Task<string> AddMagnet(Aria2Settings settings, string magnet, CancellationToken cancellationToken = default);
        Task<string> AddTorrent(Aria2Settings settings, byte[] torrent, CancellationToken cancellationToken = default);
        Task<bool> RemoveTorrent(Aria2Settings settings, string gid, CancellationToken cancellationToken = default);
        Task<bool> RemoveCompletedTorrent(Aria2Settings settings, string gid, CancellationToken cancellationToken = default);
        Task<Dictionary<string, string>> GetGlobals(Aria2Settings settings, CancellationToken cancellationToken = default);
        Task<List<Aria2Status>> GetTorrents(Aria2Settings settings, CancellationToken cancellationToken = default);
        Task<Aria2Status> GetFromGID(Aria2Settings settings, string gid, CancellationToken cancellationToken = default);
    }

    public class Aria2Proxy : IAria2Proxy
    {
        private readonly IHttpClient _httpClient;

        public Aria2Proxy(IHttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<string> GetVersion(Aria2Settings settings, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "aria2.getVersion", cancellationToken, GetToken(settings));

            var element = response.XPathSelectElement("./methodResponse/params/param/value");

            var version = new Aria2Version(element);

            return version.Version;
        }

        public async Task<Aria2Status> GetFromGID(Aria2Settings settings, string gid, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "aria2.tellStatus", cancellationToken, GetToken(settings), gid);

            var element = response.XPathSelectElement("./methodResponse/params/param/value");

            return new Aria2Status(element);
        }

        private async Task<List<Aria2Status>> GetTorrentsMethod(Aria2Settings settings, string method, CancellationToken cancellationToken = default,  params object[] args)
        {
            var allArgs = new List<object> { GetToken(settings) };
            if (args.Any())
            {
                allArgs.AddRange(args);
            }

            var response = await ExecuteRequest(settings, method, cancellationToken, allArgs.ToArray());

            var element = response.XPathSelectElement("./methodResponse/params/param/value/array/data");

            var torrents = element?.Elements()
                               .Select(x => new Aria2Status(x))
                               .ToList()
                           ?? new List<Aria2Status>();
            return torrents;
        }

        public async Task<List<Aria2Status>> GetTorrents(Aria2Settings settings, CancellationToken cancellationToken = default)
        {
            var active = await GetTorrentsMethod(settings, "aria2.tellActive", cancellationToken);

            var waiting = await GetTorrentsMethod(settings, "aria2.tellWaiting", cancellationToken, 0, 10 * 1024);

            var stopped = await GetTorrentsMethod(settings, "aria2.tellStopped", cancellationToken, 0, 10 * 1024);

            var items = new List<Aria2Status>();

            items.AddRange(active);
            items.AddRange(waiting);
            items.AddRange(stopped);

            return items;
        }

        public async Task<Dictionary<string, string>> GetGlobals(Aria2Settings settings, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "aria2.getGlobalOption", cancellationToken, GetToken(settings));

            var element = response.XPathSelectElement("./methodResponse/params/param/value");

            var result = new Aria2Dict(element);

            return result.Dict;
        }

        public async Task<string> AddMagnet(Aria2Settings settings, string magnet, CancellationToken cancellationToken = default)
        {
            var options = new Dictionary<string, string>();

            if (settings.Directory.IsNotNullOrWhiteSpace())
            {
                options.Add("dir", settings.Directory);
            }

            var response = await ExecuteRequest(settings, "aria2.addUri", cancellationToken, GetToken(settings), new List<string> { magnet }, options);
            var gid = response.GetStringResponse();

            return gid;
        }

        public async Task<string> AddTorrent(Aria2Settings settings, byte[] torrent, CancellationToken cancellationToken = default)
        {
            // Aria2's second parameter is an array of URIs and needs to be sent if options are provided, this satisfies that requirement.
            var emptyListOfUris = new List<string>();
            var options = new Dictionary<string, string>();

            if (settings.Directory.IsNotNullOrWhiteSpace())
            {
                options.Add("dir", settings.Directory);
            }

            var response = await ExecuteRequest(settings, "aria2.addTorrent", cancellationToken, GetToken(settings), torrent, emptyListOfUris, options);
            var gid = response.GetStringResponse();

            return gid;
        }

        public async Task<bool> RemoveTorrent(Aria2Settings settings, string gid, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "aria2.forceRemove", cancellationToken, GetToken(settings), gid);

            var gidres = response.GetStringResponse();

            return gid == gidres;
        }

        public async Task<bool> RemoveCompletedTorrent(Aria2Settings settings, string gid, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "aria2.removeDownloadResult", cancellationToken, GetToken(settings), gid);

            var result = response.GetStringResponse();

            return result == "OK";
        }

        private string GetToken(Aria2Settings settings)
        {
            return $"token:{settings?.SecretToken}";
        }

        private async Task<XDocument> ExecuteRequest(Aria2Settings settings, string methodName, CancellationToken cancellationToken = default, params object[] args)
        {
            var requestBuilder = new XmlRpcRequestBuilder(settings.UseSsl, settings.Host, settings.Port, settings.RpcPath)
            {
                LogResponseContent = true,
            };

            var request = requestBuilder.Call(methodName, args).Build();

            var response = await _httpClient.ExecuteAsync(request, cancellationToken);

            var doc = XDocument.Parse(response.Content);

            var faultElement = doc.XPathSelectElement("./methodResponse/fault");

            if (faultElement != null)
            {
                var fault = new Aria2Fault(faultElement);

                throw new DownloadClientException($"Aria2 returned error code {fault.FaultCode}: {fault.FaultString}");
            }

            return doc;
        }
    }
}
