using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Alvoxa
{
    /// <summary>
    /// Base for the row classes. The views update rows in place instead of
    /// rebuilding the list every state event (otherwise the scrollbar would
    /// jump back to the top while you are reading it), which means the row
    /// has to announce when one of its values changed.
    /// </summary>
    public abstract class Notify : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise([CallerMemberName] string name = null)
        {
            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(name));
            }
        }

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }
            field = value;
            Raise(name);
            return true;
        }
    }
}
