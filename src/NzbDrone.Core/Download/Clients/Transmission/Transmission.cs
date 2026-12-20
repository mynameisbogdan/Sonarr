using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Localization;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Core.RemotePathMappings;

namespace NzbDrone.Core.Download.Clients.Transmission
{
    public class Transmission : TransmissionBase
    {
        public override string Name => "Transmission";

        public Transmission(ITransmissionProxy proxy,
                            ITorrentFileInfoReader torrentFileInfoReader,
                            IHttpClient httpClient,
                            IConfigService configService,
                            IDiskProvider diskProvider,
                            IRemotePathMappingService remotePathMappingService,
                            ILocalizationService localizationService,
                            IBlocklistService blocklistService,
                            Logger logger)
            : base(proxy, torrentFileInfoReader, httpClient, configService, diskProvider, remotePathMappingService, localizationService, blocklistService, logger)
        {
        }

        public override async Task<bool> HasLabelsSupport(CancellationToken cancellationToken = default) => await HasClientVersion(4, 0, cancellationToken);

        public override async Task MarkItemAsImported(DownloadClientItem downloadClientItem, CancellationToken cancellationToken = default)
        {
            if (!await HasLabelsSupport(cancellationToken))
            {
                throw new NotSupportedException($"{Name} does not support marking items as imported");
            }

            // set post-import category
            if (Settings.TvImportedCategory.IsNotNullOrWhiteSpace() &&
                Settings.TvImportedCategory != Settings.TvCategory)
            {
                var hash = downloadClientItem.DownloadId.ToLowerInvariant();
                var torrents = await _proxy.GetTorrents(new[] { hash }, Settings, cancellationToken);
                var torrent = torrents.FirstOrDefault();

                if (torrent == null)
                {
                    _logger.Warn("Could not find torrent with hash \"{0}\" in Transmission.", hash);
                    return;
                }

                try
                {
                    var labels = torrent.Labels.ToHashSet(StringComparer.InvariantCultureIgnoreCase);
                    labels.Add(Settings.TvImportedCategory);

                    if (Settings.TvCategory.IsNotNullOrWhiteSpace())
                    {
                        labels.Remove(Settings.TvCategory);
                    }

                    await _proxy.SetTorrentLabels(hash, labels, Settings, cancellationToken);
                }
                catch (DownloadClientException ex)
                {
                    _logger.Warn(ex, "Failed to set post-import torrent label \"{0}\" for {1} in Transmission.", Settings.TvImportedCategory, downloadClientItem.Title);
                }
            }
        }

        protected override async Task<ValidationFailure> ValidateVersion(CancellationToken cancellationToken = default)
        {
            var versionString = await _proxy.GetClientVersion(Settings, true, cancellationToken);

            _logger.Debug("Transmission version information: {0}", versionString);

            var versionResult = Regex.Match(versionString, @"(?<!\(|(\d|\.)+)(\d|\.)+(?!\)|(\d|\.)+)").Value;
            var version = Version.Parse(versionResult);

            if (version < new Version(2, 40))
            {
                return new ValidationFailure(string.Empty, _localizationService.GetLocalizedString("DownloadClientValidationErrorVersion", new Dictionary<string, object> { { "clientName", Name }, { "requiredVersion", "2.40" }, { "reportedVersion", version } }));
            }

            return null;
        }
    }
}
