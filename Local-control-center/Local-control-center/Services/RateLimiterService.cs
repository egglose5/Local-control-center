namespace LaserControl.Services
{
    /// <summary>
    /// Simple in-memory per-IP rate limiter.
    /// </summary>
    public class RateLimiterService
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, Queue<DateTime>> _attempts = new();
        private const int MaxAttempts = 10;
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        public bool IsAllowed(string key)
        {
            lock (_lock)
            {
                if (!_attempts.TryGetValue(key, out var q))
                {
                    q = new Queue<DateTime>();
                    _attempts[key] = q;
                }
                var now = DateTime.UtcNow;
                while (q.Count > 0 && now - q.Peek() > Window)
                    q.Dequeue();
                if (q.Count >= MaxAttempts)
                    return false;
                q.Enqueue(now);
                return true;
            }
        }
    }
}
