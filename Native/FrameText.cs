using Keen.VRage.Core.Input;

namespace SE2ML.Native;

// One editor subscription per client world. Consume committed text, never derive it from key codes.
internal sealed class FrameText : IDisposable
{
    private readonly Action<IMETextDelegate> unsubscribe;
    private readonly Func<bool> accepts;
    private readonly char[] buffer=new char[1024];
    private int count;
    private bool closed;

    internal FrameText(Action<IMETextDelegate> subscribe,Action<IMETextDelegate> unsubscribe,Func<bool> accepts)
    {
        this.unsubscribe=unsubscribe;
        this.accepts=accepts;
        subscribe(Receive);
    }

    private bool Allowed()
    {
        try { return !closed && accepts(); }
        catch { return false; }
    }

    private void Receive(IInputMethodEditor source,ReadOnlySpan<char> text)
    {
        lock(buffer)
        {
            if(!Allowed()) { Clear(); return; }
            foreach(char c in text)
            {
                if(count==buffer.Length) break;
                if(c=='\0') continue;
                bool pending=count>0 && char.IsHighSurrogate(buffer[count-1]);
                if(char.IsLowSurrogate(c) && !pending) continue;
                if(pending && !char.IsLowSurrogate(c)) count--;
                buffer[count++]=c;
            }
        }
    }

    internal string Drain()
    {
        lock(buffer)
        {
            int length=count;
            if(length>0 && char.IsHighSurrogate(buffer[length-1])) length--;
            string result=length>0 && Allowed() ? new string(buffer,0,length) : "";
            Clear();
            return result;
        }
    }

    private void Clear()
    {
        Array.Clear(buffer,0,count);
        count=0;
    }

    public void Dispose()
    {
        lock(buffer)
        {
            if(closed) return;
            closed=true;
            Clear();
        }
        unsubscribe(Receive);
    }
}
