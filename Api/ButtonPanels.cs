using System.Collections.Immutable;

namespace SE2ML;

public sealed record ButtonPanelSpec(Guid ComponentId,int ButtonCount) : BlockSpecialization(ComponentId);

/// <summary>One entry for each physical button on the native toolbar, in zero-based order.</summary>
public sealed record ButtonPanelReading(ImmutableArray<bool> Assigned)
{
    public ImmutableArray<string?> Labels { get; init; }=[];
    public string? GetLabel(int index) => !Labels.IsDefault && (uint)index<(uint)Labels.Length ? Labels[index] : null;
    public bool IsAssigned(int index) => !Assigned.IsDefault && (uint)index<(uint)Assigned.Length && Assigned[index];
}

/// <summary>The native activation signal includes the result and slot, but no player identity.</summary>
public readonly record struct ButtonPress(long BlockId,int Index,bool Success,bool HasReference,bool HasAction);

internal static class ButtonAccess
{
    internal static Func<long,long,int,CancellationToken,Task<bool>>? Request;
}

public sealed partial class ModContext
{
    /// <summary>Includes failed activations, as reported by the SE2 toolbar.</summary>
    public event Action<ButtonPress>? ButtonPressed;

    internal void Publish(ButtonPress press)
    {
        if(!JobStopping.IsCancellationRequested) NotifyEach(ButtonPressed,press,"Button pressed");
    }

    /// <summary>Requests an assigned button in an offline local world. True means the server
    /// accepted the request. The action itself may fail, see ButtonPressed for its result.</summary>
    public async Task<bool> PressButtonAsync(long id,int index,CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(!BlockSystems.CanEdit(this,id) || Session?.LocalPlayerId is not long viewer ||
            GetDevice(id) is not { Working:true, Buttons:{ } buttons } || !buttons.IsAssigned(index) ||
            Volatile.Read(ref ButtonAccess.Request) is not { } handler) return false;
        return await handler(id,viewer,index,linked.Token).ConfigureAwait(false);
    }
}
