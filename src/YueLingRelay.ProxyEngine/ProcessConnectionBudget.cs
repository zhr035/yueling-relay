using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

internal sealed record ConnectionLimits(int MaxConcurrentHandshakes = 256, int MaxLaneTunnels = 2048,
    int MaxProcessHandshakes = 512, int MaxProcessTunnels = 4096);

// One short critical section for both scopes. Never hold it across I/O or registry calls.
internal sealed class ProcessConnectionBudget(ConnectionLimits limits)
{
    private readonly Lock sync = new();
    private int handshakes, tunnels;

    internal sealed class Lane(ProcessConnectionBudget process)
    {
        internal Lane CreateSibling() => new(process);

        private int handshakes, tunnels;

        internal (int Handshakes, int Tunnels, int ProcessHandshakes, int ProcessTunnels) Usage
        {
            get { lock (process.sync) return (handshakes, tunnels, process.handshakes, process.tunnels); }
        }

        private bool Full => tunnels >= process.Limits.MaxLaneTunnels || process.tunnels >= process.Limits.MaxProcessTunnels;

        internal Lease? TryBegin()
        {
            lock (process.sync)
            {
                if (Full || handshakes >= process.Limits.MaxConcurrentHandshakes ||
                    process.handshakes >= process.Limits.MaxProcessHandshakes) return null;
                handshakes++;
                process.handshakes++;
                return new(this);
            }
        }

        internal sealed class Lease(Lane lane) : IDisposable
        {
            private enum Phase { Handshake, Tunnel, Released }
            private Phase phase;

            // Other handshakes can win the last slot while this one is connecting.
            internal void Promote()
            {
                lock (lane.Process.sync)
                {
                    if (phase != Phase.Handshake) throw new InvalidOperationException();
                    if (lane.Full) throw new ProxyException(ErrorCode.YL3022);
                    lane.handshakes--;
                    lane.Process.handshakes--;
                    lane.tunnels++;
                    lane.Process.tunnels++;
                    phase = Phase.Tunnel;
                }
            }

            public void Dispose()
            {
                lock (lane.Process.sync)
                {
                    if (phase == Phase.Handshake)
                    {
                        lane.handshakes--;
                        lane.Process.handshakes--;
                    }
                    else if (phase == Phase.Tunnel)
                    {
                        lane.tunnels--;
                        lane.Process.tunnels--;
                    }
                    phase = Phase.Released;
                }
            }
        }

        private ProcessConnectionBudget Process => process;
    }

    private ConnectionLimits Limits => limits;
}
