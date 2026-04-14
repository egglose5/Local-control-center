namespace LaserControl.Services
{
    /// <summary>
    /// In-memory armed state with TTL. Thread-safe.
    /// ARM must be called before FIRE; armed state expires after ArmTtlSeconds.
    /// </summary>
    public class ArmedStateService
    {
        private readonly object _lock = new();
        private bool _armed;
        private DateTime _armedUntilUtc;
        private string? _armedByUser;

        public bool IsArmed
        {
            get
            {
                lock (_lock)
                {
                    if (_armed && DateTime.UtcNow > _armedUntilUtc)
                        _armed = false;
                    return _armed;
                }
            }
        }

        public string? ArmedByUser { get { lock (_lock) { return _armedByUser; } } }

        public DateTime ArmedUntilUtc { get { lock (_lock) { return _armedUntilUtc; } } }

        public void Arm(string user, int ttlSeconds)
        {
            lock (_lock)
            {
                _armed = true;
                _armedUntilUtc = DateTime.UtcNow.AddSeconds(ttlSeconds);
                _armedByUser = user;
            }
        }

        public bool TryDisarm()
        {
            lock (_lock)
            {
                if (!_armed) return false;
                _armed = false;
                return true;
            }
        }
    }
}
