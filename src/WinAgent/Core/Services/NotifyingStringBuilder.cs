using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

namespace WinAgent.Core.Services
{
    public class NotifyingStringBuilder : INotifyPropertyChanged
    {
        private readonly StringBuilder _inner = new StringBuilder();

        public event PropertyChangedEventHandler PropertyChanged;

        public int Length => _inner.Length;

        public void Append(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _inner.Append(text);
            Notify();
        }

        public void Append(char c)
        {
            _inner.Append(c);
            Notify();
        }

        public void AppendLine(string text = "")
        {
            _inner.AppendLine(text);
            Notify();
        }

        public void Clear()
        {
            _inner.Clear();
            Notify();
        }

        public void Insert(int index, string text)
        {
            _inner.Insert(index, text);
            Notify();
        }

        public void Remove(int start, int length)
        {
            _inner.Remove(start, length);
            Notify();
        }

        public override string ToString() => _inner.ToString();

        private void Notify([CallerMemberName] string prop = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop ?? "Content"));
        }
    }
}
