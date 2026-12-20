using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NzbDrone.Common.Cache
{
    public interface ICached
    {
        void Clear();
        void ClearExpired();
        void Remove(string key);
        int Count { get; }
    }

    public interface ICached<T> : ICached
    {
        void Set(string key, T value, TimeSpan? lifetime = null);
        T Get(string key, Func<T> func, TimeSpan? lifeTime = null);
        Task<T> GetAsync(string key, Func<CancellationToken, Task<T>> func, TimeSpan? lifeTime = null, CancellationToken cancellationToken = default);
        T Find(string key);

        ICollection<T> Values { get; }
    }
}
