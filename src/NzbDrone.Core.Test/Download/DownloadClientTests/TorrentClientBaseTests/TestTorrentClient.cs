using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Http;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download;
using NzbDrone.Core.Localization;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.TorrentClientBaseTests
{
    public class TestTorrentClient : TorrentClientBase<TestTorrentClientSettings>
    {
        public TestTorrentClient(ITorrentFileInfoReader torrentFileInfoReader,
            IHttpClient httpClient,
            IConfigService configService,
            IDiskProvider diskProvider,
            IRemotePathMappingService remotePathMappingService,
            ILocalizationService localizationService,
            IBlocklistService blocklistService,
            Logger logger)
            : base(torrentFileInfoReader, httpClient, configService, diskProvider, remotePathMappingService, localizationService, blocklistService, logger)
        {
        }

        public override string Name => "Test Torrent Client";

        // Overridable per-test so the shared fixture can exercise both the torrent-file
        // and magnet-fallback code paths without depending on a concrete client.
        private bool _preferTorrentFile;
        public override bool PreferTorrentFile => _preferTorrentFile;
        public void SetPreferTorrentFile(bool value) => _preferTorrentFile = value;

        protected override Task<string> AddFromMagnetLink(RemoteEpisode remoteEpisode, string hash, string magnetLink, CancellationToken cancellationToken = default) => Task.FromResult(hash);
        protected override Task<string> AddFromTorrentFile(RemoteEpisode remoteEpisode, string hash, string filename, byte[] fileContent, CancellationToken cancellationToken = default) => Task.FromResult(hash);

        public override IAsyncEnumerable<DownloadClientItem> GetItems(CancellationToken cancellationToken = default) => AsyncEnumerable.Empty<DownloadClientItem>();
        public override Task RemoveItem(DownloadClientItem item, bool deleteData, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public override Task<DownloadClientInfo> GetStatus(CancellationToken cancellationToken = default) => Task.FromResult(new DownloadClientInfo { IsLocalhost = true });

        protected override Task Test(List<ValidationFailure> failures, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }
}
