using System.Collections.Concurrent;

namespace SE2ML;

/// <summary>SE2 text mode and style. Font size and padding use the game's native units.</summary>
public sealed record TextSurfaceSettings(string Text,bool ShowText,float FontSize,HudColor TextColor,
    HudColor Background,HudAlignment Alignment,float Padding,bool PreserveAspectRatio);
public sealed record TextSurfaceInfo(long BlockId,int Index,string Name,int Width,int Height,
    TextSurfaceSettings Settings,bool HasImages,bool ClaimedByThisMod,bool Pending)
{
    public bool SpriteMode { get; init; }
    /// <summary>True after the local renderer has submitted the latest frame to the active LCD target.</summary>
    public bool FrameSubmitted { get; init; }
    internal object? Lease { get; init; }
}

internal static class SurfaceAccess
{
    internal sealed class Slot(TextSurfaceInfo info)
    {
        internal TextSurfaceInfo Live=info;
        internal ModContext? Owner;
        internal object? Lease;
        internal long Identity;
        internal CancellationToken Token;
        internal TextSurfaceSettings? Draft;
        internal string? Label;
        // Only the current writer sees a logical blank in place of its own marker. Keep the actual
        // replicated text in Live so another writer can never claim it following a lost permission.
        internal TextSurfaceSettings WriterSettings => Draft ??
            (Label!=null && Live.Settings.Text==Label ? Live.Settings with { Text="" } : Live.Settings);
        internal LcdFrame? Graphics,Submitted;
        internal Func<string,float,HudPoint?>? Measure;
        internal void ClearGraphics()
        {
            if(Label!=null) LcdAccess.Ready.TryRemove(Label,out _);
            Graphics=Submitted=null;
            Label=null;
        }
        internal bool Reserved;
        internal bool Releasing;
        internal bool Owns(ModContext owner) => Owner==owner && Identity==owner.Session?.LocalPlayerId && Token==owner.JobStopping &&
            !Token.IsCancellationRequested && !Releasing;
        internal void Reset()
        {
            ClearGraphics();
            Owner=null;
            Lease=null;
            Token=default;
            Draft=null;
            Releasing=false;
        }
    }
    internal static readonly ConcurrentDictionary<(long,int),Slot> Slots=[];
    internal static bool Claimed(long block,int index)
    {
        if(!Slots.TryGetValue((block,index),out var slot)) return false;
        lock(slot) return slot.Owner!=null;
    }
}

public sealed partial class ModContext
{
    /// <summary>Read a native panel. The writer sees its pending text until confirmed on the simulation thread.</summary>
    public TextSurfaceInfo? GetTextSurface(long blockId,int index=0)
    {
        if(JobStopping.IsCancellationRequested || !SurfaceAccess.Slots.TryGetValue((blockId,index),out var slot)) return null;
        lock(slot)
        {
            if(!slot.Owns(this)) return slot.Live;
            return slot.Live with { Settings=slot.WriterSettings,ClaimedByThisMod=true,
                SpriteMode=slot.Graphics!=null,FrameSubmitted=slot.Graphics!=null && ReferenceEquals(slot.Graphics,slot.Submitted),
                Lease=slot.Lease,Pending=slot.Draft!=null };
        }
    }

    /// <summary>Exclusively reserve an editable empty LCD until release or world exit.</summary>
    public bool TryClaimTextSurface(long blockId,int index=0)
    {
        var token=JobStopping;
        if(token.IsCancellationRequested || !SurfaceAccess.Slots.TryGetValue((blockId,index),out var slot)) return false;
        lock(slot)
        {
            if(Session?.LocalPlayerId is not long identity || !(OwnershipAccess.CanEdit(blockId) || OwnershipAccess.OwnsBare(blockId))) return false;
            if(slot.Owner!=null) return slot.Owns(this);
            if(slot.Reserved || slot.Live.HasImages || !string.IsNullOrEmpty(slot.Live.Settings.Text)) return false;
            slot.Token=token;
            slot.Identity=identity;
            slot.Lease=new object();
            slot.Owner=this;
            return true;
        }
    }

    /// <summary>Queue an edit against a previously read snapshot. A true result means queued, not yet committed.</summary>
    public bool TrySetTextSurface(TextSurfaceInfo expected,TextSurfaceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(settings);
        if(settings.Text==null || settings.Text.Length>100000 || !float.IsFinite(settings.FontSize) ||
            settings.FontSize<=0 || !float.IsFinite(settings.Padding) || settings.Padding<0 ||
            !Enum.IsDefined(settings.Alignment)) return false;
        if(!SurfaceAccess.Slots.TryGetValue((expected.BlockId,expected.Index),out var slot)) return false;
        lock(slot)
        {
            if(!slot.Owns(this) || !(OwnershipAccess.CanEdit(expected.BlockId) || OwnershipAccess.OwnsBare(expected.BlockId)) || !expected.ClaimedByThisMod ||
                slot.Lease!=expected.Lease || expected.Settings!=slot.WriterSettings) return false;
            slot.ClearGraphics();
            slot.Draft=settings;
            return true;
        }
    }

    /// <summary>Restore the original surface only if it still matches the last acknowledged edit.</summary>
    public bool ReleaseTextSurface(long blockId,int index=0)
    {
        if(!SurfaceAccess.Slots.TryGetValue((blockId,index),out var slot)) return false;
        lock(slot)
        {
            if(!slot.Owns(this)) return false;
            slot.Releasing=true;
            return true;
        }
    }
}
