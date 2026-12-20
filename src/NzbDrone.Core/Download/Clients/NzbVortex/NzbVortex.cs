using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Localization;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Download.Clients.NzbVortex
{
    public class NzbVortex : UsenetClientBase<NzbVortexSettings>
    {
        private readonly INzbVortexProxy _proxy;

        public NzbVortex(INzbVortexProxy proxy,
                       IHttpClient httpClient,
                       IConfigService configService,
                       IDiskProvider diskProvider,
                       IRemotePathMappingService remotePathMappingService,
                       IValidateNzbs nzbValidationService,
                       Logger logger,
                       ILocalizationService localizationService)
            : base(httpClient, configService, diskProvider, remotePathMappingService, nzbValidationService, logger, localizationService)
        {
            _proxy = proxy;
        }

        protected override async Task<string> AddFromNzbFile(RemoteEpisode remoteEpisode, string filename, byte[] fileContent, CancellationToken cancellationToken = default)
        {
            var priority = remoteEpisode.IsRecentEpisode() ? Settings.RecentTvPriority : Settings.OlderTvPriority;

            var response = await _proxy.DownloadNzb(fileContent, filename, priority, Settings, cancellationToken);

            if (response == null)
            {
                throw new DownloadClientException("Failed to add nzb {0}", filename);
            }

            return response;
        }

        public override string Name => "NZBVortex";

        public override async IAsyncEnumerable<DownloadClientItem> GetItems([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var vortexQueue = await _proxy.GetQueue(30, Settings, cancellationToken);

            foreach (var vortexQueueItem in vortexQueue)
            {
                var queueItem = new DownloadClientItem();

                queueItem.DownloadClientInfo = DownloadClientItemClientInfo.FromDownloadClient(this, false);
                queueItem.DownloadId = vortexQueueItem.AddUUID ?? vortexQueueItem.Id.ToString();
                queueItem.Category = vortexQueueItem.GroupName;
                queueItem.Title = vortexQueueItem.UiTitle;
                queueItem.TotalSize = vortexQueueItem.TotalDownloadSize;
                queueItem.RemainingSize = vortexQueueItem.TotalDownloadSize - vortexQueueItem.DownloadedSize;
                queueItem.RemainingTime = null;
                queueItem.CanBeRemoved = true;
                queueItem.CanMoveFiles = true;

                if (vortexQueueItem.IsPaused)
                {
                    queueItem.Status = DownloadItemStatus.Paused;
                }
                else
                {
                    switch (vortexQueueItem.State)
                {
                    case NzbVortexStateType.Waiting:
                        queueItem.Status = DownloadItemStatus.Queued;
                        break;
                    case NzbVortexStateType.Done:
                        queueItem.Status = DownloadItemStatus.Completed;
                        break;
                    case NzbVortexStateType.UncompressFailed:
                    case NzbVortexStateType.CheckFailedDataCorrupt:
                    case NzbVortexStateType.BadlyEncoded:
                        queueItem.Status = DownloadItemStatus.Failed;
                        break;
                    default:
                        queueItem.Status = DownloadItemStatus.Downloading;
                        break;
                }
                }

                queueItem.OutputPath = await GetOutputPath(vortexQueueItem, queueItem, cancellationToken);

                if (vortexQueueItem.State == NzbVortexStateType.PasswordRequest)
                {
                    queueItem.IsEncrypted = true;
                }

                if (queueItem.Status == DownloadItemStatus.Completed)
                {
                    queueItem.RemainingTime = TimeSpan.Zero;
                }

                yield return queueItem;
            }
        }

        public override async Task RemoveItem(DownloadClientItem item, bool deleteData, CancellationToken cancellationToken = default)
        {
            // Try to find the download by numerical ID, otherwise try by AddUUID

            if (int.TryParse(item.DownloadId, out var id))
            {
                await _proxy.Remove(id, deleteData, Settings, cancellationToken);
            }
            else
            {
                var queue = await _proxy.GetQueue(30, Settings, cancellationToken);
                var queueItem = queue.FirstOrDefault(c => c.AddUUID == item.DownloadId);

                if (queueItem != null)
                {
                    await _proxy.Remove(queueItem.Id, deleteData, Settings, cancellationToken);
                }
            }
        }

        protected async Task<List<NzbVortexGroup>> GetGroups(CancellationToken cancellationToken = default)
        {
            return await _proxy.GetGroups(Settings, cancellationToken);
        }

        public override Task<DownloadClientInfo> GetStatus(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new DownloadClientInfo
            {
                IsLocalhost = Settings.Host.IsLocalhostAddress()
            });
        }

        protected override async Task Test(List<ValidationFailure> failures, CancellationToken cancellationToken = default)
        {
            failures.AddIfNotNull(await TestConnection(cancellationToken));
            failures.AddIfNotNull(await TestApiVersion(cancellationToken));
            failures.AddIfNotNull(await TestAuthentication(cancellationToken));
            failures.AddIfNotNull(await TestCategory(cancellationToken));
        }

        private async Task<ValidationFailure> TestConnection(CancellationToken cancellationToken = default)
        {
            try
            {
                await _proxy.GetVersion(Settings, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error(ex, "Unable to connect to NZBVortex");

                return new NzbDroneValidationFailure("Host", _localizationService.GetLocalizedString("DownloadClientValidationUnableToConnect", new Dictionary<string, object> { { "clientName", Name } }))
                       {
                           DetailedDescription = ex.Message
                       };
            }

            return null;
        }

        private async Task<ValidationFailure> TestApiVersion(CancellationToken cancellationToken = default)
        {
            try
            {
                var response = await _proxy.GetApiVersion(Settings, cancellationToken);
                var version = new Version(response.ApiLevel);

                if (version.Major < 2 || (version.Major == 2 && version.Minor < 3))
                {
                    return new ValidationFailure("Host",
                        _localizationService.GetLocalizedString("DownloadClientValidationErrorVersion",
                            new Dictionary<string, object>
                                { { "clientName", Name }, { "requiredVersion", "2.3" }, { "reportedVersion", version } }));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error(ex, "Unable to connect to NZBVortex");
                return new NzbDroneValidationFailure("Host",  _localizationService.GetLocalizedString("DownloadClientValidationUnableToConnect", new Dictionary<string, object> { { "clientName", Name } }));
            }

            return null;
        }

        private async Task<ValidationFailure> TestAuthentication(CancellationToken cancellationToken = default)
        {
            try
            {
                await _proxy.GetQueue(1, Settings, cancellationToken);
            }
            catch (NzbVortexAuthenticationException)
            {
                return new ValidationFailure("ApiKey", _localizationService.GetLocalizedString("DownloadClientValidationApiKeyIncorrect"));
            }

            return null;
        }

        private async Task<ValidationFailure> TestCategory(CancellationToken cancellationToken = default)
        {
            var group = (await GetGroups(cancellationToken)).FirstOrDefault(c => c.GroupName == Settings.TvCategory);

            if (group == null)
            {
                if (Settings.TvCategory.IsNotNullOrWhiteSpace())
                {
                    return new NzbDroneValidationFailure("TvCategory", _localizationService.GetLocalizedString("DownloadClientValidationGroupMissing"))
                    {
                        DetailedDescription = _localizationService.GetLocalizedString("DownloadClientValidationGroupMissingDetail", new Dictionary<string, object> { { "clientName", Name } })
                    };
                }
            }

            return null;
        }

        private async Task<OsPath> GetOutputPath(NzbVortexQueueItem vortexQueueItem, DownloadClientItem queueItem, CancellationToken cancellationToken = default)
        {
            var outputPath = _remotePathMappingService.RemapRemoteToLocal(Settings.Host, new OsPath(vortexQueueItem.DestinationPath));

            if (outputPath.FileName == vortexQueueItem.UiTitle)
            {
                return outputPath;
            }

            // If the release isn't done yet, skip the files check and return null
            if (vortexQueueItem.State != NzbVortexStateType.Done)
            {
                return new OsPath(null);
            }

            var filesResponse = await _proxy.GetFiles(vortexQueueItem.Id, Settings, cancellationToken);

            if (filesResponse.Count > 1)
            {
                var message = _localizationService.GetLocalizedString("DownloadClientNzbVortexMultipleFilesMessage", new Dictionary<string, object> { { "outputPath", outputPath } });

                queueItem.Status = DownloadItemStatus.Warning;
                queueItem.Message = message;

                _logger.Debug(message);
            }

            return new OsPath(Path.Combine(outputPath.FullPath, filesResponse.First().FileName));
        }
    }
}
