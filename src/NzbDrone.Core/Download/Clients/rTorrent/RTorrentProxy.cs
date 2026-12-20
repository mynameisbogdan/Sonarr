using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.XPath;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Extensions;

namespace NzbDrone.Core.Download.Clients.RTorrent
{
    public interface IRTorrentProxy
    {
        Task<string> GetVersion(RTorrentSettings settings, CancellationToken cancellationToken = default);
        Task<List<RTorrentTorrent>> GetTorrents(RTorrentSettings settings, CancellationToken cancellationToken = default);

        Task AddTorrentFromUrl(string torrentUrl, string label, RTorrentPriority priority, string directory, RTorrentSettings settings, CancellationToken cancellationToken = default);
        Task AddTorrentFromFile(string fileName, byte[] fileContent, string label, RTorrentPriority priority, string directory, RTorrentSettings settings, CancellationToken cancellationToken = default);
        Task RemoveTorrent(string hash, RTorrentSettings settings, CancellationToken cancellationToken = default);
        Task SetTorrentLabel(string hash, string label, RTorrentSettings settings, CancellationToken cancellationToken = default);
        Task<bool> HasHashTorrent(string hash, RTorrentSettings settings, CancellationToken cancellationToken = default);
        Task PushTorrentUniqueView(string hash, string view, RTorrentSettings settings, CancellationToken cancellationToken = default);
    }

    public class RTorrentProxy : IRTorrentProxy
    {
        private readonly IHttpClient _httpClient;

        public RTorrentProxy(IHttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<string> GetVersion(RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var document = await ExecuteRequest(settings, "system.client_version", cancellationToken);

            return document.Descendants("string").FirstOrDefault()?.Value ?? "0.0.0";
        }

        public async Task<List<RTorrentTorrent>> GetTorrents(RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var document = await ExecuteRequest(settings,
                "d.multicall2",
                cancellationToken,
                "",
                "",
                "d.name=", // string
                "d.hash=", // string
                "d.base_path=", // string
                "d.custom1=", // string (label)
                "d.size_bytes=", // long
                "d.left_bytes=", // long
                "d.down.rate=", // long (in bytes / s)
                "d.ratio=", // long
                "d.is_open=", // long
                "d.is_active=", // long
                "d.complete=", // long
                "d.timestamp.finished="); // long (unix timestamp)

            var torrents = document.XPathSelectElement("./methodResponse/params/param/value/array/data")
                               ?.Elements()
                               .Select(x => new RTorrentTorrent(x))
                               .ToList()
                           ?? new List<RTorrentTorrent>();

            return torrents;
        }

        public async Task AddTorrentFromUrl(string torrentUrl, string label, RTorrentPriority priority, string directory, RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var args = new List<object> { "", torrentUrl };
            args.AddRange(GetCommands(label, priority, directory));

            XDocument response;

            if (settings.AddStopped)
            {
                response = await ExecuteRequest(settings, "load.normal", cancellationToken, args.ToArray());
            }
            else
            {
                response = await ExecuteRequest(settings, "load.start", cancellationToken, args.ToArray());
            }

            if (response.GetIntResponse() != 0)
            {
                throw new DownloadClientException("Could not add torrent: {0}.", torrentUrl);
            }
        }

        public async Task AddTorrentFromFile(string fileName, byte[] fileContent, string label, RTorrentPriority priority, string directory, RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var args = new List<object> { "", fileContent };
            args.AddRange(GetCommands(label, priority, directory));

            XDocument response;

            if (settings.AddStopped)
            {
                response = await ExecuteRequest(settings, "load.raw", cancellationToken, args.ToArray());
            }
            else
            {
                response = await ExecuteRequest(settings, "load.raw_start", cancellationToken, args.ToArray());
            }

            if (response.GetIntResponse() != 0)
            {
                throw new DownloadClientException("Could not add torrent: {0}.", fileName);
            }
        }

        public async Task SetTorrentLabel(string hash, string label, RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "d.custom1.set", cancellationToken, hash, label);

            if (response.GetStringResponse() != label)
            {
                throw new DownloadClientException("Could not set label to {1} for torrent: {0}.", hash, label);
            }
        }

        public async Task PushTorrentUniqueView(string hash, string view, RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "d.views.push_back_unique", cancellationToken, hash, view);

            if (response.GetIntResponse() != 0)
            {
                throw new DownloadClientException("Could not push unique view {0} for torrent: {1}.", view, hash);
            }
        }

        public async Task RemoveTorrent(string hash, RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            var response = await ExecuteRequest(settings, "d.erase", cancellationToken, hash);

            if (response.GetIntResponse() != 0)
            {
                throw new DownloadClientException("Could not remove torrent: {0}.", cancellationToken, hash);
            }
        }

        public async Task<bool> HasHashTorrent(string hash, RTorrentSettings settings, CancellationToken cancellationToken = default)
        {
            try
            {
                var response = await ExecuteRequest(settings, "d.name", cancellationToken, hash);
                var name = response.GetStringResponse();

                if (name.IsNullOrWhiteSpace())
                {
                    return false;
                }

                var metaTorrent = name == (hash + ".meta");

                return !metaTorrent;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return false;
            }
        }

        private string[] GetCommands(string label, RTorrentPriority priority, string directory)
        {
            var result = new List<string>();

            if (label.IsNotNullOrWhiteSpace())
            {
                result.Add("d.custom1.set=" + label);
            }

            if (priority != RTorrentPriority.Normal)
            {
                result.Add("d.priority.set=" + (int)priority);
            }

            if (directory.IsNotNullOrWhiteSpace())
            {
                result.Add("d.directory.set=" + directory);
            }

            return result.ToArray();
        }

        private async Task<XDocument> ExecuteRequest(RTorrentSettings settings, string methodName, CancellationToken cancellationToken = default, params object[] args)
        {
            var requestBuilder = new XmlRpcRequestBuilder(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase)
            {
                LogResponseContent = true,
            };

            if (!settings.Username.IsNullOrWhiteSpace())
            {
                requestBuilder.NetworkCredential = new NetworkCredential(settings.Username, settings.Password);
            }

            var request = requestBuilder.Call(methodName, args).Build();

            var response = await _httpClient.ExecuteAsync(request, cancellationToken);

            var doc = XDocument.Parse(response.Content);

            var faultElement = doc.XPathSelectElement("./methodResponse/fault");

            if (faultElement != null)
            {
                var fault = new RTorrentFault(faultElement);

                throw new DownloadClientException($"rTorrent returned error code {fault.FaultCode}: {fault.FaultString}");
            }

            return doc;
        }
    }
}
