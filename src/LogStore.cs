using System;
using System.Collections.Generic;

namespace UUAutoBoost
{
    /// <summary>
    /// Bounded, thread-safe log buffer that outlives the main window, so the window can be
    /// destroyed while the app runs in the tray without losing history.
    /// </summary>
    public class LogStore
    {
        private const int MaxLines = 300;
        private readonly Queue<string> _lines = new Queue<string>();
        private readonly object _lock = new object();
        private string _lastLine = "";

        public event Action<string> LineAdded;

        public string LastLine
        {
            get { lock (_lock) { return _lastLine; } }
        }

        public void Add(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }
            lock (_lock)
            {
                _lines.Enqueue(line);
                while (_lines.Count > MaxLines)
                {
                    _lines.Dequeue();
                }
                _lastLine = line;
            }
            Action<string> handler = LineAdded;
            if (handler != null)
            {
                handler(line);
            }
        }

        public void AddMessage(string text)
        {
            Add(string.Format("[{0}] {1}", DateTime.Now.ToString("HH:mm:ss"), text));
        }

        public string[] Snapshot()
        {
            lock (_lock)
            {
                return _lines.ToArray();
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _lines.Clear();
                _lastLine = "";
            }
        }
    }
}
