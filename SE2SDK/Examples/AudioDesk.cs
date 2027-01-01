using SE2ML;

public sealed class Entry : SE2Mod
{
    private HudWindow? window;
    private readonly Dictionary<string,(float Gain,IDisposable Request)> controls=new();
    private SoundPlayback? voice;

    private void Set(string key,float value,Func<float,IDisposable> create)
    {
        var next=value<1?create(value):null;
        if(controls.Remove(key,out var previous)) previous.Request.Dispose();
        if(next!=null) controls.Add(key,(value,next));
    }

    protected override void OnLoad()
    {
        Api.RegisterCommand(Api.Id,"Open sound sliders, or use voice, list or block <id>",(args,_)=>Task.FromResult(Run(args)));
    }

    private string Run(string[] args)
    {
        if(Api.World==null)return "Load a world first.";
        if(args is ["list"])
            return string.Join(Environment.NewLine,Api.ActiveSounds.DistinctBy(s=>(s.Path,s.BlockId))
                .Take(30).Select(s=>$"{s.Group} {s.BlockId} {s.Path} {s.AppliedVolume:0.00}"));
        if(args is ["voice"])
        {
            if(!Api.Audio.WaveOutput)return "Windows audio unavailable.";
            var file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"SE2AudioDesk","voice.wav");
            if(!File.Exists(file))return $"Put your PCM16 recording at {file}";
            try
            {
                var clip=WaveEffect.Load(file);
                voice?.Dispose();
                voice=Api.PlayVoice(clip);
                return voice==null?"Playback unavailable.":"Voice queued.";
            }
            catch(Exception e){return e.Message;}
        }
        long? selected=null;
        if(args.Length!=0)
        {
            if(args is not ["block",var text] || !long.TryParse(text,out var id) ||
                !Api.ActiveSounds.Any(s=>s.BlockId==id))return "Choose an active block from the list.";
            selected=id;
        }
        window?.Dispose();
        window=Api.CreateHudWindow("audio","Audio Desk");
        foreach(var group in new[]{SoundGroup.Engines,SoundGroup.Tools,SoundGroup.Machinery,SoundGroup.Voice,
            SoundGroup.CustomEffects,SoundGroup.Atmospheric,SoundGroup.Hydrogen,SoundGroup.Ion,SoundGroup.Wheels,
            SoundGroup.HandWelder,SoundGroup.HandGrinder,SoundGroup.HandDrill,SoundGroup.ShipWelder,
            SoundGroup.ShipGrinder,SoundGroup.ShipDrill,SoundGroup.Refinery,SoundGroup.Assembler})
        {
            string key=group.ToString();
            // The first window may have opened before the world acquired a save ID.
            float fallback=controls.TryGetValue(key,out var active)?active.Gain:1;
            string label=group==SoundGroup.CustomEffects?"WAV effects":key;
            window.BindSlider(key,label,0,1,fallback,v=>Set(key,v,g=>Api.ScaleSoundGroup(group,g)));
        }
        if(selected is long block)
            {
            string key=block.ToString();
            float current=controls.TryGetValue(key,out var control)?control.Gain:1;
            window.Slider($"Block {block}",0,1,current,v=>Set(key,v,g=>Api.ScaleBlockSound(block,g)));
        }
        return window.TryOpen()?$"Audio controls open. {Api.ActiveSounds.Length} game sounds detected.":"HUD busy.";
    }

    protected override void OnWorldUnloaded(WorldInfo world)
    {
        window?.Dispose();
        window=null;
        voice?.Dispose();
        voice=null;
        foreach(var rule in controls.Values)rule.Request.Dispose();
        controls.Clear();
    }
}
