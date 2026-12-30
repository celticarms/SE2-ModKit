using Keen.VRage.Core.Input;
using Pad=Keen.VRage.Core.Input.GameControllerInputs;
using Keen.VRage.Core.Render;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

internal static class ClientIO
{
    private static readonly (DigitalInput Input,GamepadButtons Button)[] buttons=[
        (Pad.DPadLeft,GamepadButtons.Left),(Pad.DPadRight,GamepadButtons.Right),
        (Pad.DPadUp,GamepadButtons.Up),(Pad.DPadDown,GamepadButtons.Down),
        (Pad.A,GamepadButtons.A),(Pad.B,GamepadButtons.B),(Pad.X,GamepadButtons.X),(Pad.Y,GamepadButtons.Y),
        (Pad.LeftShoulder,GamepadButtons.LeftShoulder),(Pad.RightShoulder,GamepadButtons.RightShoulder),
        (Pad.View,GamepadButtons.View),(Pad.Menu,GamepadButtons.Menu),
        (Pad.LeftThumbstickPress,GamepadButtons.LeftStick),(Pad.RightThumbstickPress,GamepadButtons.RightStick)];

    internal static GamepadState ReadPad(IInputDevice device,int slot,long connection)
    {
        GamepadButtons down=0;
        foreach(var (input,button) in buttons)
            if(input.IsActive(device)) down|=button;
        float Axis(AnalogInput input,int min=-1)
        {
            float raw=input.GetValue(device);
            return float.IsFinite(raw) ? Math.Clamp(raw,min,1) : 0f;
        }
        return new(slot,connection,device.Name,down,
            Axis(Pad.LeftThumbstickX),Axis(Pad.LeftThumbstickY),
            Axis(Pad.RightThumbstickX),Axis(Pad.RightThumbstickY),
            Axis(Pad.LeftTrigger,0),Axis(Pad.RightTrigger,0));
    }

    internal static KeyboardState ReadKeys(IInputDevice? keyboard)
    {
        KeyboardState keys=default;
        if(keyboard is { HasActive:true })
            foreach(var id in KeyboardInputs.Inputs.Keys)
                if(keyboard.GetDigitalState(id)) keys=keys.With(id.Index);
        return keys;
    }

    internal static PointerSnapshot ReadMouse(IInputDevice? mouse)
    {
        if(mouse==null) return default;
        var p=MouseInputs.Position.GetPosition(mouse,PointerStateKind.Absolute);
        var delta=MouseInputs.Position.GetPosition(mouse,PointerStateKind.Relative);
        var wheel=MouseInputs.VerticalWheel.GetValue(mouse);
        MouseButtons buttons=MouseButtons.None;
        if(MouseInputs.Left.IsActive(mouse)) buttons|=MouseButtons.Left;
        if(MouseInputs.Middle.IsActive(mouse)) buttons|=MouseButtons.Middle;
        if(MouseInputs.Right.IsActive(mouse)) buttons|=MouseButtons.Right;
        if(MouseInputs.Button4.IsActive(mouse)) buttons|=MouseButtons.X1;
        if(MouseInputs.Button5.IsActive(mouse)) buttons|=MouseButtons.X2;
        return new(p.X,p.Y,delta.X,delta.Y,(int)MathF.Round(wheel*120),buttons);
    }

    internal delegate void WriteText(Vector2 position,string text,ColorSRGB color,float scale,bool ignoreBounds,
        IMeshConsumer.TextAlignmentEnum alignment,TimeSpan timeout);

    internal static void Render(List<HudText> text,WriteText write)
    {
        foreach(var entry in text)
        {
            var c=entry.Color;
            var align=entry.Align switch
            {
                HudAlignment.Center=>IMeshConsumer.TextAlignmentEnum.AlignCenter,
                HudAlignment.Right=>IMeshConsumer.TextAlignmentEnum.AlignRight,
                _=>IMeshConsumer.TextAlignmentEnum.AlignLeft
            };
            write(new Vector2(entry.X,entry.Y),entry.Text,new ColorSRGB(c.R,c.G,c.B,c.A),
                entry.Scale,false,align,TimeSpan.Zero);
        }
    }
}
