using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NzbDrone.Common.Http;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.ThingiProvider;

namespace NzbDrone.Core.Indexers
{
    public interface IIndexer : IProvider
    {
        bool SupportsRss { get; }
        bool SupportsSearch { get; }
        DownloadProtocol Protocol { get; }
        IEnumerable<FailDownloads> DefaultFailDownloads { get; }

        Task<IList<ReleaseInfo>> FetchRecent(CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(SeasonSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(SingleEpisodeSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(DailyEpisodeSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(DailySeasonSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(AnimeEpisodeSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(AnimeSeasonSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        Task<IList<ReleaseInfo>> Fetch(SpecialEpisodeSearchCriteria searchCriteria, CancellationToken cancellationToken = default);
        HttpRequest GetDownloadRequest(string link);
    }
}
