using SE2ML;
using SE2ML.Tools;

// Only exercise our freshly generated template in an isolated directory.
internal static class SdkProbe
{
    internal static async Task Run(string output)
    {
        ModelMarker portMarker=new("LargeConveyor_Front_02",null,new CameraMatrix() with {M41=.125,M42=1.375,M43=-1.875});
        BlockModelInfo sampleModel=new(Guid.NewGuid(),"press",default,default,default,1,false,
            [portMarker,new("ConveyorLarge_Left01",null,default),new("ConveyorTop",null,default),new("Terminal_Front_01",null,default)],[]);
        if(sampleModel.ConveyorPorts.Length!=3 || sampleModel.FindAttachment("largeconveyor_front_02")?.LocalPosition!=new WorldPoint(.125,1.375,-1.875))
            throw new Exception("Native attachment lookup failed");
        var timeline=AnimationTimeline.Parse("0,0,0;1,2,1;3,0,0");
        if(timeline.Sample(2).Travel!=1 || timeline.Sample(3,false).Light!=0 ||
            new EmissiveAnimation(timeline).Sample(TimeSpan.FromSeconds(4))!=1)
            throw new Exception("Nonuniform timeline failed");
        try { AnimationTimeline.Parse("0,0,0;0,1,1");throw new Exception("Zero interval accepted"); }
        catch(ArgumentException){}
        CellBounds envelope=new(new(-5,-10,-7),new(6,11,8));
        var geometry=new CubeGeometry(envelope,[envelope],[new(new(0,1,0),envelope,null)],false,1,null);
        if(envelope.SizeMetres!=new WorldPoint(3,5.5,4)||!geometry.HasMountFace(new(0,1,0))||geometry.HasMountFace(new(0,-1,0)))
            throw new Exception("Studio envelope or attachment face mismatch.");
        var folder=new DirectoryInfo(output);
        if(!folder.GetFiles().Select(f=>f.Name).Order().SequenceEqual(["SdkProbe.mod.dll","SdkProbe.mod.json"]))
            throw new Exception("The starter mod should ship just its assembly and manifest.");
        var observer=ModHost.Create("SdkObserver",Console.WriteLine);
        var console=new Commands(observer);
        async Task Expect(string text)
        {
            var result=await console.Execute("SdkProbe");
            if(!result.Contains(text)) throw new Exception($"Expected {text}, received {result}");
        }
        ModManager.Start(folder);
        try
        {
            await Expect("Load a world first");
            var cargo=new BlockInfo(0,7,Guid.NewGuid(),"Container"){HasInventory=true,GridName="North",Properties=new("Test",new(1,2,3),new(2,3,4),1,1,1)};
            var refinery=new BlockInfo(0,7,Guid.NewGuid(),"Processing"){HasProduction=true,GridName="North"};
            LoaderRuntime.PublishSession([cargo,refinery],(index,id)=>{
                DeviceAccess.Current[id]=new(index==0 ? DeviceKind.Cargo : DeviceKind.Refinery,
                    "Translated label",true,true,true,false);
                if(index==0) InventoryAccess.Publish(id,[new(new(id,0),42,100,null,null,[],[])]);
            });
            observer.Transition(new(1) { StorageId=Guid.NewGuid().ToString("N") },true);
            var client = new SessionInfo("SDK",true,false,true,null,null,1,null);
            ClientAccess.Open(client,[new(cargo.DefinitionId,"Cargo","Cargo test",default,1,1,1,1,false)]);
            long frame=0;
            List<HudText> hud=[];
            void Tick(CubeBuilderInfo? tool,bool visible=true,string? screen="CharacterHUDScreen") => ClientAccess.Tick(++frame,
                client with { CubeBuilder=tool },default,hud,gui:new(true,false,visible,screen,null,1920,1080));
            var events=new List<PlacementState?>();
            var controlled=observer.Blocks().First();
            OwnershipAccess.Blocks[controlled.Id]=new(controlled.Id,7,2,1,true,false,true);
            if(!controlled.Allows(1,PlayerPermission.BasicUse) || controlled.Allows(2,PlayerPermission.EditProperties) ||
                controlled.Allows(1,PlayerPermission.AdvancedUse) || controlled.CanEditProperties)
                throw new Exception("Permission scope failed.");
            client=client with { LocalOnly=true,Role=NetworkRole.SinglePlayer };
            Tick(null);
            if(!controlled.CanEditProperties) throw new Exception("Local edit permission missing.");
            await OperationsProbe.Check(observer,controlled,()=>Tick(null),console);
            await AutomationProbe.Check(observer,controlled,()=>Tick(null));
            var testRecipe=Guid.NewGuid();
            var testItem=Guid.NewGuid();
            client=client with { RecipeCatalog=new RecipeCatalog([], [new(testRecipe,"Test","Test",TimeSpan.FromSeconds(1),[],[new(testItem,2)])],[],[]) };
            Tick(null);
            await AutomationProbe.Stock(observer,controlled,new(testRecipe,testItem,11,2));
            client=client with { RecipeCatalog=RecipeCatalog.Empty };
            Tick(null);
            OwnershipAccess.Blocks.TryRemove(controlled.Id,out _);
            if(controlled.CanEditProperties || await controlled.TrySetEnabledAsync(true,false))
                throw new Exception("Revoked permission allowed a write.");
            using var subscription=observer.OnPlacementChanged(events.Add);
            var idle=new CubeBuilderInfo(false,null,null,null) { WaitingForPlayerData=true };
            Tick(null);
            Tick(idle);
            if(await console.Execute("SdkProbe builder")!="Builder idle | Symmetry syncing" ||
                observer.TrySetBuildSymmetry(true)) throw new Exception("Pending symmetry was writable or reported as off.");
            idle=idle with { UseSymmetry=false, WaitingForPlayerData=false };
            Tick(idle);
            if(await console.Execute("SdkProbe builder")!="Builder idle | Symmetry off")
                throw new Exception("Replicated symmetry was not visible.");
            var selected=idle with { Active=true, GridId=7, DefinitionId=cargo.DefinitionId, CanPlace=true,
                Alignment=new(default,new(0,1,0),default,new(1,2,3)) };
            Tick(selected);
            Tick(selected with { BuildDistance=5 });
            if(events.Count!=4 || observer.Placement?.Cell!=new GridCell(1,2,3) ||
                !(await console.Execute("SdkProbe BUILDER")).Contains("Grid 7"))
                throw new Exception("Placement filtering failed.");
            var missed = (selected with { Alignment=default(BuilderAlignment) }).WithValidTarget();
            if(missed.GridId!=null || missed.Alignment!=null || missed.CanPlace!=true ||
                (selected with { Alignment=null }).WithValidTarget().GridId!=null)
                throw new Exception("Lost face retained a stale target.");
            Tick(missed);
            if(observer.GetPlacementPreview() is not { Face:null, State.GridId:null, State.Cell:null })
                throw new Exception("Invalid placement target.");
            var origin = selected with { Alignment=new(default,new(0,1,0),new(0,-1,0),default) };
            Tick(origin.WithValidTarget());
            var placementReport=await console.Execute("SdkProbe builder");
            if(!placementReport.Contains("Cell (0, 0, 0)") || !placementReport.Contains("Normal (0, 1, 0)") ||
                !placementReport.Contains("Cargo test") || !placementReport.Contains("Can place True"))
                throw new Exception("Valid origin lost: "+placementReport);
            var blocked=selected with { CanPlace=false, Failures=PlacementFailure.Collision | PlacementFailure.Distance };
            Tick(blocked);
            Tick(blocked);
            if(hud.Count!=2 || hud[1].X!=960 || !hud[1].Text.Contains("Collision / Out of reach") ||
                !(await console.Execute("SdkProbe builder")).Contains("Collision / Out of reach"))
                throw new Exception("Missing combined failure feedback.");
            var restricted=blocked with { Failures=PlacementFailure.Ownership };
            Tick(restricted);
            if(hud.Count!=2 || !hud[1].Text.Contains("Ownership restriction"))
                throw new Exception("Reason-only change did not update HUD.");
            Tick(restricted,true,"TerminalScreen");
            if(hud.Count!=0) throw new Exception("Overlay visible in terminal.");
            Tick(restricted,false);
            if(hud.Count!=0) throw new Exception("Overlay visible with hidden UI.");
            await console.Execute("SdkProbe hud off");
            Tick(restricted);
            if(hud.Count!=0) throw new Exception("HUD toggle failed.");
            await console.Execute("SdkProbe hud on");
            Tick(restricted);
            if(hud.Count!=2) throw new Exception("HUD did not resume.");
            Tick(null);
            if(hud.Count!=0) throw new Exception("HUD survived tool loss.");
            if(events.Count!=9 || events[^1]!=null) throw new Exception("Lost placement transitions.");
            subscription.Dispose();
            Tick(idle);
            if(events.Count!=9) throw new Exception("Disposed placement observer fired.");
            var camera=new CameraInfo(1920,1080,1,.1f,
                new(1,0,0,0, 0,1,0,0, 0,0,1,0, 200000,10,-40,1),
                new(1,0,0,0, 0,1,0,0, 0,0,-1,-1, 0,0,-1,0));
            if(!camera.TryProject(new(200000,10,-60),out var center) || center!=new HudPoint(960,540)
                || camera.TryProject(new(200000,10,-39),out _) || camera.TryProject(new(200040,10,-60),out _))
                throw new Exception("Invalid marker projection.");
            var shapes=new List<DrawShape>();
            var stateBlock=observer.Blocks().First(b=>b.Info.HasInventory);
            using(var pcm=new MemoryStream())
            {
                using var w=new BinaryWriter(pcm,System.Text.Encoding.ASCII,true);
                w.Write("RIFF"u8); w.Write(36+1600); w.Write("WAVEfmt "u8); w.Write(16);
                w.Write((ushort)1); w.Write((ushort)1); w.Write(8000); w.Write(16000);
                w.Write((ushort)2); w.Write((ushort)16); w.Write("data"u8); w.Write(1600); w.Write(new byte[1600]);
                pcm.Position=0;
                var clip=new WaveEffect(pcm);
                if(clip.Duration!=TimeSpan.FromMilliseconds(100) || clip.Channels!=1) throw new Exception("Wave metadata");
                pcm.Position=20;w.Write((ushort)3);pcm.Position=0;
                try { _=new WaveEffect(pcm);throw new Exception("Non-PCM accepted"); } catch(InvalidDataException){}
                pcm.SetLength(44);pcm.Position=0;
                try { _=new WaveEffect(pcm);throw new Exception("Truncated RIFF accepted"); } catch(InvalidDataException){}
                Console.WriteLine("WAV decoding, duration and invalid data checks passed.");
            }
            var pulse=new EmissiveAnimation(TimeSpan.FromSeconds(2),0,1,0);
            if(pulse.Sample(TimeSpan.FromMilliseconds(500))!=.5f || pulse.Sample(TimeSpan.FromSeconds(1))!=1 ||
                pulse.Sample(TimeSpan.FromSeconds(2))!=0) throw new Exception("Unexpected brightness curve");
            try { _=new EmissiveAnimation(TimeSpan.FromSeconds(1),0,float.NaN); throw new Exception("Bad keyframe accepted"); }
            catch(ArgumentException) { }
            int clicks=0;
            var type=stateBlock.Info.DefinitionId;
            using(var tab=observer.Terminal.RegisterBlockTab(type,"Test machine",b=>[
                new(new("probe","Probe",TerminalKind.Button),_=>clicks++)]))
            {
                var panel=observer.Terminal.Panels().Single(p=>p.Tab=="Test machine");
                var field=panel.Read(stateBlock).Single();
                panel.Apply(stateBlock,field,new(),default);
                var unrelated=new Block(observer,stateBlock.Info with {DefinitionId=Guid.NewGuid()});
                if(panel.Read(unrelated).Length!=0 || clicks!=1) throw new Exception("Definition filter");
                try { panel.Apply(unrelated,field,new(),default); throw new Exception("Stale dispatch accepted"); }
                catch(InvalidOperationException) { }
            }
            Console.WriteLine("Animation keyframes and definition-specific terminal dispatch passed.");
            var persistent=stateBlock.State("counter",0);
            if(!persistent.IsPersistent) throw new Exception("Block persistence missing");
            persistent.Set(14);
            if(stateBlock.State("counter",0).Value!=14) throw new Exception("Failed to reopen component");
            var kick=ModContext.VelocityImpulse(new(3,4,0),10,2);
            if(kick!=new WorldPoint(12,16,0) || await observer.BrakeGridAsync(999)) throw new Exception("Impulse cap");
            int runs=0;
            bool signal=false;
            using(var rule=observer.When(_=>signal,t=>{runs++;return Task.CompletedTask;}))
            {
                Tick(null); signal=true; Tick(null); Tick(null); signal=false; Tick(null); signal=true; Tick(null);
            }
            if(runs!=2) throw new Exception("Edge trigger");
            int hits=0;
            var testClient=client with { Camera=camera, Character=new(-101,1,"Test",default,default,CharacterMotion.Ground,true,1,1,false,false,1,null,null),
                Interaction=new(stateBlock.Id,-101,new(new("Use","UseTerminal",default),InteractionAction.OpenTerminal,InteractionAction.None),
                    true,5,new(200000,10,-42),null) };
            using(var action=observer.WorldAction("Probe",new(0x74,Ctrl:true),b=>b.Id==stateBlock.Id,b=>hits++))
            {
                var chordKeys=default(KeyboardState).With(17).With(0x74);
                foreach(var keys in new[]{default(KeyboardState),chordKeys,chordKeys,default(KeyboardState)})
                    ClientAccess.Tick(++frame,testClient,keys,hud,gui:new(true,false,true,"CharacterHUDScreen",null,1920,1080),geometry:shapes);
            }
            if(hits!=1) throw new Exception("World button activation "+hits);
            Console.WriteLine("Saved component, impulse cap, automation edges and world-space action passed.");
            void Draw(KeyboardState keys=default,MouseButtons buttons=0,bool focus=true) =>
                ClientAccess.Tick(++frame,client with { Camera=camera },keys,hud,
                    pointer:new(1536,370,0,0,0,buttons),gui:new(focus,true,true,"CharacterHUDScreen",null,1920,1080),geometry:shapes);
            bool heldOrder=false;
            ProductionReport testReport=new(42,8,1,[new("Tank",1,0,1,"Busy")]);
            using(observer.AddProductionDashboard(()=>testReport,()=>heldOrder,value=>heldOrder=value))
            {
                Draw();
                Draw(buttons:MouseButtons.Left,focus:false);
                if(heldOrder) throw new Exception("Unfocused production click");
                Draw();
                Draw(buttons:MouseButtons.Left);
                Draw(buttons:MouseButtons.Left);
                if(!heldOrder || !hud.Any(t=>t.Text=="Resume")) throw new Exception("Order pause failed");
                Draw();
                Draw(default(KeyboardState).With(17).With(16).With(80));
                if(heldOrder) throw new Exception("Order resume failed");
                testReport=testReport with {Orders=[..Enumerable.Repeat(testReport.Orders[0],5),new("Last",0,0,1,"Busy")]};
                Draw(default(KeyboardState).With(17).With(16).With(78));
                Draw();
                if(!hud.Any(t=>t.Text.StartsWith("Last ")) || !hud.Any(t=>t.Text=="Page 2/2")) throw new Exception("Paging failed");
            }
            testReport=testReport with {Orders=[testReport.Orders[0]]};
            using(var controls=observer.CreateProductionControls(()=>testReport,()=>heldOrder,value=>heldOrder=value))
            {
                if(!controls.TryOpen()) throw new Exception("Production cursor rejected");
                HudCursor.Captured=HudCursor.Owner;
                Draw();
                Draw(buttons:MouseButtons.Left);
                Draw(buttons:MouseButtons.Left);
                if(!heldOrder || !controls.HasCursor) throw new Exception("Captured pause failed");
                Draw();
                Draw(buttons:MouseButtons.Left);
                if(heldOrder) throw new Exception("Captured resume failed");
                Draw(default(KeyboardState).With(27));
                if(controls.IsOpen) throw new Exception("Cursor still open after Escape");
                HudCursor.Captured=null;
            }
            Console.WriteLine("Production pause, cursor capture and release, held mouse, focus, resume and page controls passed.");
            await console.Execute("SdkProbe panel on");
            Draw();
            if(!hud.Any(t=>t.Text.StartsWith("REFINERIES")) || !shapes.Any(s=>s.Kind==DrawKind.ScreenQuad))
                throw new Exception("Missing panel.");
            Draw(default(KeyboardState).With(0x76));
            Draw(default(KeyboardState).With(0x76));
            if(!hud.Any(t=>t.Text=="Pin")) throw new Exception("Marker missing or repeated on hold.");
            Draw(buttons:MouseButtons.Left,focus:false);
            if(!hud.Any(t=>t.Text=="Pin")) throw new Exception("Unfocused click.");
            Draw();
            Draw(buttons:MouseButtons.Left);
            if(hud.Any(t=>t.Text=="Pin")) throw new Exception("Click failed.");
            await console.Execute("SdkProbe pin");
            Draw();
            if(!hud.Any(t=>t.Text=="Pin")) throw new Exception("Console pin failed.");
            await console.Execute("SdkProbe panel off");
            Draw();
            bool toggle=false;
            using(var widgets=observer.AddHud(ui=>{
                ui.Progress(new(10,20,80,5),1.5,HudColor.White);
                ui.Progress(new(10,30,80,5),double.NaN,HudColor.White);
                toggle=ui.Toggle(new(1500,360,100,30),"Test",toggle);
            }))
            {
                Draw(buttons:MouseButtons.Left);
                Draw(buttons:MouseButtons.Left);
                if(!toggle || shapes.Count!=4 || shapes[1].B.X!=90)
                    throw new Exception("Toggle edge or progress bounds failed.");
            }
            Draw();
            if(shapes.Count!=0 || hud.Count!=0) throw new Exception("Panel survived toggle.");
            if(!(await console.Execute("SdkProbe edit")).Contains("Return to the game"))
                throw new Exception("SDK editor did not open.");
            var editor=HudCursor.Owner ?? throw new Exception("No cursor request.");
            using var rival=observer.CreateHudWindow("rival","Second");
            if(rival.TryOpen()) throw new Exception("Multiple cursor owners.");
            HudCursor.Captured=editor;
            void Edit(float x,float y,bool down=false,string text="",KeyboardState keys=default,int wheel=0,bool right=false)
                => ClientAccess.Tick(++frame,client with { Camera=camera },keys,hud,
                    pointer:new(x,y,0,0,wheel,down ? MouseButtons.Left : right ? MouseButtons.Right : 0),
                    gui:new(true,true,true,"CharacterHUDScreen",null,1920,1080),
                    geometry:shapes,textInput:text,editor:HudCursor.Captured);
            // 456 x 498 window starts at (732,204) on this viewport.
            Edit(1045,329,true);
            Edit(1200,329);
            if(!hud.Any(t=>t.Text=="100")) throw new Exception("Slider did not clamp at the end.");
            Edit(950,389,true); Edit(950,389);
            Edit(1220,434,true); Edit(1220,434);
            if(!hud.Any(t=>t.Text.StartsWith("Amber"))) throw new Exception("Dropdown did not select.");
            Edit(950,454,true); Edit(950,454,text:"x😀");
            if(!hud.Any(t=>t.Text=="Pinx😀|") || observer.Frame?.TextInput!="")
                throw new Exception("Text routing failed.");
            Edit(950,454,keys:default(KeyboardState).With(8));
            if(!hud.Any(t=>t.Text=="Pinx|")) throw new Exception("Grapheme deletion failed.");
            Edit(950,520,true); Edit(950,520);
            if(!hud.Any(t=>t.Text=="Off")) throw new Exception("Checkbox did not toggle.");
            Edit(930,276,true); Edit(930,276);
            if(!hud.Any(t=>t.Text=="Item")) throw new Exception("Inventory tab failed. "+string.Join(",",hud.Select(h=>h.Text)));
            Edit(1110,276,true); Edit(1110,276);
            if(!hud.Any(t=>t.Text=="Block ID")) throw new Exception("Cargo table failed.");
            Edit(820,220,true); Edit(620,120,true); Edit(620,120);
            if(!hud.Any(t=>t.Text=="Monitor settings" && t.X==552 && t.Y==114))
                throw new Exception("Drag delta failed.");
            await console.Execute("mods reload SdkProbe");
            HudCursor.Captured=null;
            if(editor.IsOpen || editor.TryOpen() || !rival.TryOpen()) throw new Exception("Reload retained cursor.");
            rival.Close();
            await console.Execute("SdkProbe edit");
            HudCursor.Captured=HudCursor.Owner;
            Edit(500,500);
            bool leaked=false;
            using var behind=observer.AddHud(ui=>leaked |= ui.Button(new(1100,200,90,50),"Behind"));
            Edit(1160,224,true);
            if(leaked || HudCursor.Owner==null) throw new Exception("Close press leaked or closed before release.");
            behind.Dispose();
            Edit(1160,224);
            if(HudCursor.Owner!=null) throw new Exception("Window close did not release input.");
            HudCursor.Captured=null;
            bool last=false;
            for(int i=0;i<7;i++) rival.Checkbox("Row "+i,false,b=>last=b);
            rival.RegisterSettings();
            if(!(await console.Execute("settings")).Contains("choose a mod")) throw new Exception("No menu.");
            HudCursor.Captured=HudCursor.Owner;
            Edit(800,300);
            if(!hud.Any(t=>t.Text=="SdkObserver") || hud.Count(t=>t.Text=="SdkProbe")!=1)
                throw new Exception("Directory entries after reload.");
            Edit(800,365,true); Edit(800,365);
            HudCursor.Captured=HudCursor.Owner;
            if(HudCursor.Owner==null || HudCursor.Owner==rival) throw new Exception("Directory handoff failed.");
            Edit(1070,220,true); Edit(1070,220);
            if(!hud.Any(t=>t.Text=="Mod settings")) throw new Exception("Missing back navigation.");
            Edit(800,300,true); Edit(800,300);
            HudCursor.Captured=HudCursor.Owner;
            if(!rival.IsOpen) throw new Exception("Missing observer.");
            Edit(950,625,wheel:-120);
            if(!hud.Any(t=>t.Text=="Row 6") || hud.Any(t=>t.Text=="Row 0")) throw new Exception("Scroll clipping.");
            Edit(950,625,true); Edit(950,625);
            if(!last) throw new Exception("Scrolled hit target failed.");
            rival.Dispose();
            using var table=observer.CreateHudWindow("data","Cargo");
            InventoryItemSnapshot[] stacks=Enumerable.Range(1,24).Select(i=>
                new InventoryItemSnapshot((uint)i,Guid.NewGuid(),"Ore","Long stack name "+i,"Ore",3,2)).ToArray();
            table.Inventory(()=>stacks);
            if(!table.TryOpen()) throw new Exception("Missing inventory.");
            HudCursor.Captured=table;
            Edit(800,360,wheel:-120);
            if(!hud.Any(t=>t.Text=="Long stack name 2") || !hud.Any(t=>t.Text=="6"))
                throw new Exception("Inventory hover, mass or scrolling.");
            stacks=[];
            Edit(800,320);
            if(!hud.Any(t=>t.Text=="No items")) throw new Exception("Inventory refresh.");
            table.Close();
            using var browser=observer.CreateHudWindow("browser","Data").Table(["Name","Count"],
                ()=>[["Iron","10"],["Stone","2"]]);
            if(!browser.TryOpen()) throw new Exception("Missing browser.");
            HudCursor.Captured=browser;
            Edit(1050,328,true); Edit(1050,328);
            if(hud.First(t=>t.Text is "Iron" or "Stone").Text!="Stone") throw new Exception("Numeric sort.");
            Edit(1050,328,true); Edit(1050,328);
            if(hud.First(t=>t.Text is "Iron" or "Stone").Text!="Iron") throw new Exception("Reverse sort.");
            Edit(800,288,true); Edit(800,288,text:"sto");
            if(hud.Any(t=>t.Text=="Iron") || !hud.Any(t=>t.Text=="Stone")) throw new Exception("Search.");
            Edit(1178,661,true); Edit(1340,790,true); Edit(1340,790);
            if(!hud.Any(t=>t.Text=="X" && t.X>1280)) throw new Exception("Resize.");
            browser.Close();
            using(var resized=observer.CreateHudWindow("browser","Resized").Checkbox("Test",true,_=>{}).Tooltip("More info"))
            {
                resized.TryOpen();
                HudCursor.Captured=resized;
                Edit(900,295);
                if(!hud.Any(t=>t.Text=="X" && t.X>1280) || !hud.Any(t=>t.Text=="More info"))
                    throw new Exception("Resize restore or tooltip.");
            }
            observer.Settings.Remove("SE2ML.HudWindow.browser");
            var a=new InventoryKey(50001,0);
            var b=new InventoryKey(50002,0);
            var ore=new InventoryItemSnapshot(1,Guid.NewGuid(),"Ore","Ore","Ore",2,4);
            InventoryAccess.Publish(a.BlockId,[new(a,8,100,null,null,[ore],[b])]);
            InventoryAccess.Publish(b.BlockId,[new(b,0,100,null,null,[],[a])]);
            int moves=0;
            var priorMove=InventoryAccess.Move;
            try
            {
                InventoryAccess.Move=(from,to,id,amount)=>
                {
                    if(from==a && to==b && id==ore.Definition && amount==1) moves++;
                    return Task.FromResult(amount);
                };
                using var transfer=observer.CreateHudWindow("transfer","Transfer").InventoryTransfer(()=>(a,b));
                transfer.TryOpen();
                HudCursor.Captured=transfer;
                Edit(800,330,true); Edit(810,330);
                if(moves!=0) throw new Exception("Same pane transfer.");
                Edit(800,330,true); Edit(1000,330,true); Edit(1000,330);
                if(moves!=0) throw new Exception("Unconfirmed transfer.");
                Edit(815,540,true); Edit(815,540); Edit(1040,616,true); Edit(1040,616);
                if(moves!=1 || !hud.Any(t=>t.Text.Contains("Moved 1 Ore"))) throw new Exception("Transfer or notification.");
                Edit(800,330,true);
                InventoryAccess.Forget(a.BlockId);
                Edit(1000,330);
                if(moves!=1) throw new Exception("Stale transfer.");
            }
            finally
            {
                InventoryAccess.Move=priorMove;
                InventoryAccess.Forget(a.BlockId);
                InventoryAccess.Forget(b.BlockId);
            }
            HudCursor.Captured=null;
            KeyChord chosen=default;
            int confirmed=0;
            using(var config=observer.CreateHudWindow("config","Bindings"))
            {
                config.BindKey("probe.key","Shortcut",new(72),value=>chosen=value)
                    .ContextMenu(()=>[new("Reset",()=>config.Confirm("Reset?",()=>confirmed++))]);
                config.TryOpen();
                HudCursor.Captured=config;
                Edit(960,404,true); Edit(960,404); Edit(960,404,keys:default(KeyboardState).With(17).With(74));
                if(chosen!=new KeyChord(74,true) || observer.Settings.Read("probe.key",default(KeyChord))!=chosen)
                    throw new Exception("Key capture or persistence.");
                observer.Settings.Remove("probe.key");
                Edit(840,412,right:true); Edit(840,412); Edit(880,435,true); Edit(880,435);
                Edit(840,565,true); Edit(840,565);
                if(confirmed!=0) throw new Exception("Cancel failed.");
                Edit(840,412,right:true); Edit(840,412); Edit(880,435,true); Edit(880,435);
                Edit(1010,565,true); Edit(1010,565);
                if(confirmed!=1) throw new Exception("Context confirmation failed.");
            }
            HudCursor.Captured=null;
            var peers=new PeerRoster();
            List<PeerChange> seen=[];
            using(var roster=observer.OnPeerChanged(seen.Add))
            {
                void Sample()=>ClientAccess.Tick(++frame,client with { Role=NetworkRole.Host,ConnectedClients=peers.Snapshot },default,hud);
                peers.Set(7,true); Sample(); peers.Set(7,true); Sample(); peers.Set(7,false); Sample();
                if(!seen.SequenceEqual([new PeerChange(7,true),new PeerChange(7,false)]) ||
                    (client with { Role=NetworkRole.RemoteClient,IsServer=false }).HasServerAuthority)
                    throw new Exception("Peer events or remote authority.");
            }
            int pressed=0,shortcuts=0;
            List<NativeTerminalState?> changes=[];
            using var listener=observer.OnNativeTerminalChanged(changes.Add);
            var chord=new KeyChord(75,true);
            using var keySub=observer.RegisterKeybinding(chord,()=>pressed++);
            using var terminalSub=observer.RegisterTerminalShortcut(chord,t=>shortcuts++);
            long linked=observer.GetBlocks().Single(block=>block.HasInventory).Id;
            void Input(bool down,string? page=null,bool chat=false) => ClientAccess.Tick(++frame,
                client with { InteractedBlockId=linked },down?default(KeyboardState).With(17).With(75):default,hud,
                gui:new GuiState(true,false,true,null,page,1920,1080){ TerminalOpen=page!=null,ChatOpen=chat });
            Input(true); Input(true); Input(false); Input(true,chat:true); Input(false,"Inventory");
            Input(true,"Inventory");
            long opened=0;
            console.OpenTerminal=(id,_,_)=>opened=id;
            var response=await console.Execute("terminal");
            if(opened!=linked) throw new Exception("Native terminal target routing failed: "+response);
            Input(true,"Control"); Input(false);
            if(pressed!=1 || shortcuts!=1 || changes.Count!=3 || changes[0]?.BlockId!=linked || changes[^1]!=null)
                throw new Exception("Hotkey or terminal routing.");
            var store=observer.Settings;
            try
            {
                store.Write("range",999);
                store.Write("color",-1);
                store.Write("label","abc");
                store.Write("enable","invalid");
                float distance=0;
                int color=-1;
                string caption="";
                bool enabled=false;
                using var form=observer.CreateHudWindow("bindings","Bindings")
                    .BindCheckbox("enable","Enabled",true,b=>enabled=b)
                    .BindSlider("range","Range",0,100,5,v=>distance=v)
                    .BindDropdown("color","Color",["Blue","Red"],1,v=>color=v)
                    .BindTextField("label","Label","",v=>caption=v);
                if(!enabled || distance!=100 || color!=1 || caption!="abc" || !form.TryOpen())
                    throw new Exception("Setting defaults or bounds.");
                HudCursor.Captured=form;
                Edit(960,345,true); Edit(960,345);
                Edit(1000,410,true);
                if(store.Read("range",0)!=999) throw new Exception("Premature slider save.");
                Edit(1045,410);
                Edit(960,478,true); Edit(960,478);
                Edit(1220,478,true); Edit(1220,478);
                Edit(960,540,true); Edit(960,540,text:"d");
                form.Close();
                using var restored=observer.CreateHudWindow("restored","Restored")
                    .BindCheckbox("enable","Enabled",true,b=>enabled=b);
                if(enabled || distance!=50 || store.Read("range",0f)!=50 ||
                    store.Read("color",-1)!=0 || store.Read("label","")!="abcd")
                    throw new Exception("Bound control persistence.");
            }
            finally
            {
                foreach(var key in new[]{"range","color","label","enable"}) store.Remove(key);
            }
            HudCursor.Captured=null;
            ClientAccess.Close();
            var query=new BlockQuery { GridName="north",Kind=DeviceKind.Cargo,HasInventory=true,Working=true };
            var handle=observer.FindBlocks(query).Single();
            if(handle.Device?.Kind!=DeviceKind.Cargo || observer.FindBlocks(query with { GridId=91 }).Length!=0 ||
                observer.FindBlocks(query with { Kind=DeviceKind.Refinery }).Length!=0)
                throw new Exception("Combined query filters failed.");
            if(observer.GetActivity(7)!=new ActivitySnapshot(1,1,42,100,1,1) ||
                observer.GetActivity(8)!=new ActivitySnapshot(0,0,0,0,0,0) ||
                !(await console.Execute("SdkProbe 8")).Contains("Cargo blocks 0") ||
                !(await console.Execute("SdkProbe -1")).Contains("Usage"))
                throw new Exception("Grid activity filters failed.");
            InventoryAccess.Forget(handle.Id);
            var initial=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var updated=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int notifications=0;
            using(var watch=observer.WatchChanges(TimeSpan.FromMilliseconds(15),()=>observer.GetActivity(),sample=>{
                Interlocked.Increment(ref notifications);
                if(sample is { CargoBlocks:1, SampledCargoBlocks:0 }) initial.TrySetResult();
                if(sample is { SampledCargoBlocks:1, CargoMassKg:42 }) updated.TrySetResult();
            }))
            {
                await initial.Task.WaitAsync(TimeSpan.FromSeconds(3));
                InventoryAccess.Publish(handle.Id,[new(new(handle.Id,0),42,100,null,null,[],[])]);
                await updated.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await Task.Delay(80);
                if(Volatile.Read(ref notifications)!=2) throw new Exception("Duplicate activity callback.");
            }
            const string report="Cargo blocks 1 | Sampled cargo 42 kg | Working refineries 1";
            await Expect(report);
            await console.Execute("mods reload SdkProbe");
            await Expect(report);
            await console.Execute("mods disable SdkProbe");
            await Expect("Unknown");
            await console.Execute("mods enable SdkProbe");
            await Expect(report);
            LoaderRuntime.PublishSession(null);
            observer.Transition(new(1),false);
            if(observer.GetActivity()!=null) throw new Exception("Activity survived world exit.");
            await Expect("Load a world first");
            LoaderRuntime.PublishSession([]);
            observer.Transition(new(2),true);
            if(handle.Exists || handle.Device!=null || !handle.Inventories.IsEmpty)
                throw new Exception("Stale handle survived world change.");
            await Expect("Cargo blocks 0 | Sampled cargo 0 kg | Working refineries 0");
            Console.WriteLine("SDK template passed commands, queries, reload, disable, enable and two worlds.");
        }
        finally
        {
            LoaderRuntime.PublishSession(null);
            ClientAccess.Close();
            ModManager.Shutdown();
            observer.Stop();
            DeviceAccess.Current.Clear();
            InventoryAccess.ClearSnapshots();
        }
    }
}
