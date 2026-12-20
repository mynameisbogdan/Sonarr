using System.Threading;
using System.Threading.Tasks;

namespace NzbDrone.Core.Download
{
    public interface IProvideImportItemService
    {
        Task<DownloadClientItem> ProvideImportItem(DownloadClientItem item, DownloadClientItem previousImportAttempt, CancellationToken cancellationToken = default);
    }

    public class ProvideImportItemService : IProvideImportItemService
    {
        private readonly IProvideDownloadClient _downloadClientProvider;

        public ProvideImportItemService(IProvideDownloadClient downloadClientProvider)
        {
            _downloadClientProvider = downloadClientProvider;
        }

        public async Task<DownloadClientItem> ProvideImportItem(DownloadClientItem item, DownloadClientItem previousImportAttempt, CancellationToken cancellationToken = default)
        {
            var client = _downloadClientProvider.Get(item.DownloadClientInfo.Id);

            return await client.GetImportItem(item, previousImportAttempt, cancellationToken);
        }
    }
}
