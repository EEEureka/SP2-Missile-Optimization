using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SP2MissileSmoke
{
    // The caller samples wind before queuing a history. Each job owns one complete
    // history, and all jobs finish before any new points or camera data are read.
    internal sealed class SmokeHistoryBatch
    {
        private readonly List<SmokeTrailHistory> _pending = new List<SmokeTrailHistory>(64);
        private readonly ParallelOptions _options;
        private readonly Action<int> _advance;
        private int _points, _frame;
        private float _dt, _turbulence, _wind;

        internal SmokeHistoryBatch(int workers)
        {
            _options = new ParallelOptions {
                TaskScheduler = TaskScheduler.Default, MaxDegreeOfParallelism = workers
            };
            _advance = AdvanceOne;
        }

        internal bool Enabled => _options.MaxDegreeOfParallelism > 1;

        internal void Add(SmokeTrailHistory history)
        {
            _points += history.Sections.Count;
            _pending.Add(history);
        }

        private void AdvanceOne(int index) =>
            _pending[index].AdvanceForFrame(_frame, _dt, _turbulence, _wind);

        internal void Run(int frame, float dt, float turbulence, float wind)
        {
            _frame = frame;
            _dt = dt;
            _turbulence = turbulence;
            _wind = wind;
            try
            {
                if (_pending.Count >= 4 && _points >= 2048 && Enabled)
                    Parallel.For(0, _pending.Count, _options, _advance);
                else
                    for (int i = 0; i < _pending.Count; i++) AdvanceOne(i);
            }
            catch
            {
                // Parallel.For has joined. The main loop picks up only unfinished
                // histories, using their completion frame to avoid advancing twice.
                _options.MaxDegreeOfParallelism = 1;
                throw;
            }
            finally
            {
                Clear();
            }
        }

        internal void Clear()
        {
            _pending.Clear();
            _points = 0;
        }
    }
}
