// 引擎：负责启动/停止音源采集与全部输出线程。
using System;
using System.Collections.Generic;

namespace AudioSync.Core
{
    internal sealed class AudioEngine : IDisposable
    {
        private readonly List<DeviceSink> _sinks = new List<DeviceSink>();
        private CaptureWorker _capture;
        private volatile float _master = 1f;
        private volatile bool _running;

        public float MasterGain
        {
            get { return _master; }
            set
            {
                float v = value;
                if (v < 0f) v = 0f;
                if (v > 1f) v = 1f;
                _master = v;
            }
        }

        public bool IsRunning { get { return _running; } }
        public CaptureWorker Capture { get { return _capture; } }

        public void Start(string sourceId, SourceKind kind, List<DeviceSink> sinks)
        {
            Stop();

            CaptureWorker cap = new CaptureWorker(sourceId, kind, 2600);
            cap.Start();
            if (!cap.WaitReady(5000) || cap.Error != null)
            {
                cap.RequestStop();
                cap.Join(1000);
                string msg = cap.Error != null ? cap.Error : "音源启动超时";
                throw new InvalidOperationException(msg);
            }

            _capture = cap;
            _sinks.Clear();

            foreach (DeviceSink s in sinks)
            {
                if (!s.RequestedEnabled) continue;
                s.Attach(cap.Ring);
                s.StartThread();
                _sinks.Add(s);
            }

            _running = true;
        }

        public void AddSinkLive(DeviceSink sink)
        {
            if (!_running || _capture == null) return;
            if (_sinks.Contains(sink)) return;
            sink.Attach(_capture.Ring);
            sink.StartThread();
            _sinks.Add(sink);
        }

        public void RemoveSinkLive(DeviceSink sink)
        {
            if (_sinks.Remove(sink)) sink.StopThread();
        }

        public void Stop()
        {
            _running = false;

            foreach (DeviceSink s in _sinks) s.StopThread();
            _sinks.Clear();

            CaptureWorker cap = _capture;
            _capture = null;
            if (cap != null)
            {
                cap.RequestStop();
                cap.Join(2000);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
