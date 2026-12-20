using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.ThingiProvider;

namespace NzbDrone.Core.Download
{
    public interface IDownloadClient : IProvider
    {
        DownloadProtocol Protocol { get; }
        Task<string> Download(RemoteEpisode remoteEpisode, IIndexer indexer, CancellationToken cancellationToken = default);
        IAsyncEnumerable<DownloadClientItem> GetItems(CancellationToken cancellationToken = default);
        IAsyncEnumerable<DownloadClientFile> GetFiles(DownloadClientItem item, CancellationToken cancellationToken = default);
        Task<DownloadClientItem> GetImportItem(DownloadClientItem item, DownloadClientItem previousImportAttempt, CancellationToken cancellationToken = default);
        Task RemoveItem(DownloadClientItem item, bool deleteData, CancellationToken cancellationToken = default);
        Task<DownloadClientInfo> GetStatus(CancellationToken cancellationToken = default);
        Task MarkItemAsImported(DownloadClientItem downloadClientItem, CancellationToken cancellationToken = default);
    }
}
