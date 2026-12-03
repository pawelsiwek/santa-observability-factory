namespace Workshop.Workers;

/// <summary>Who is at an easel right now: elves_busy gauge + elf numbers for the tracking page.</summary>
public sealed class ElfFloor(WorkshopOptions options)
{
    private readonly bool[] _easels = new bool[Math.Max(options.ElfCount, 1)];
    private int _busy;

    public int Busy => Volatile.Read(ref _busy);
    public int Count => _easels.Length;

    public Seat Enter()
    {
        Interlocked.Increment(ref _busy);
        lock (_easels)
        {
            for (var i = 0; i < _easels.Length; i++)
            {
                if (_easels[i]) continue;
                _easels[i] = true;
                return new Seat(this, i);
            }
        }
        return new Seat(this, -1);
    }

    private void Leave(int index)
    {
        Interlocked.Decrement(ref _busy);
        if (index < 0) return;
        lock (_easels) _easels[index] = false;
    }

    public sealed class Seat(ElfFloor floor, int index) : IDisposable
    {
        private int _disposed;
        public int Number => index < 0 ? floor.Count : index + 1;
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) floor.Leave(index); }
    }
}
