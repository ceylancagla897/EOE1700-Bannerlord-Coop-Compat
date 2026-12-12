namespace EOE1700Setup;

/// <summary>Thread-safe overall progress 0..1 with ETA estimate.</summary>
public sealed class ProgressHub
{
    private readonly object _gate = new();
    private DateTime _startedUtc = DateTime.UtcNow;
    private double _phaseStart;
    private double _phaseEnd = 1;
    private double _fraction;
    private string _status = "Bekliyor";
    private bool _running;
    private bool _failed;
    private string? _error;

    public event Action? Changed;

    public double Fraction
    {
        get { lock (_gate) return _fraction; }
    }

    public string Status
    {
        get { lock (_gate) return _status; }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    public bool Failed
    {
        get { lock (_gate) return _failed; }
    }

    public string? Error
    {
        get { lock (_gate) return _error; }
    }

    public TimeSpan? Eta
    {
        get
        {
            lock (_gate)
            {
                if (!_running || _fraction < 0.02 || _fraction >= 0.999) return null;
                var elapsed = DateTime.UtcNow - _startedUtc;
                var remain = elapsed.TotalSeconds * (1.0 - _fraction) / _fraction;
                if (remain < 0 || double.IsNaN(remain) || double.IsInfinity(remain)) return null;
                return TimeSpan.FromSeconds(Math.Min(remain, 60 * 60 * 12));
            }
        }
    }

    public void Start(string status = "Kurulum basliyor...")
    {
        lock (_gate)
        {
            _startedUtc = DateTime.UtcNow;
            _running = true;
            _failed = false;
            _error = null;
            _fraction = 0;
            _phaseStart = 0;
            _phaseEnd = 1;
            _status = status;
        }
        Changed?.Invoke();
    }

    public void BeginPhase(double startInclusive, double endExclusive, string status)
    {
        lock (_gate)
        {
            _phaseStart = Math.Clamp(startInclusive, 0, 1);
            _phaseEnd = Math.Clamp(endExclusive, _phaseStart, 1);
            _fraction = _phaseStart;
            _status = status;
        }
        Changed?.Invoke();
    }

    public void PhaseProgress(double local01, string? status = null)
    {
        local01 = Math.Clamp(local01, 0, 1);
        lock (_gate)
        {
            _fraction = _phaseStart + (_phaseEnd - _phaseStart) * local01;
            if (status != null) _status = status;
        }
        Changed?.Invoke();
    }

    public void Report(double overall01, string status)
    {
        lock (_gate)
        {
            _fraction = Math.Clamp(overall01, 0, 1);
            _status = status;
        }
        Changed?.Invoke();
    }

    public void Complete(string status = "Tamamlandi")
    {
        lock (_gate)
        {
            _fraction = 1;
            _status = status;
            _running = false;
        }
        Changed?.Invoke();
    }

    public void Fail(string error)
    {
        lock (_gate)
        {
            _failed = true;
            _error = error;
            _status = "HATA: " + error;
            _running = false;
        }
        Changed?.Invoke();
    }
}
