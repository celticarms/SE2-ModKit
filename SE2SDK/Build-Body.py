"""Build five original meshes for the configurable machine envelope."""
import bpy, pathlib, sys, math
root=pathlib.Path(sys.argv[sys.argv.index('--')+1])
accent=sys.argv[sys.argv.index('--')+2]
import json
cfg=json.loads((root.parents[1]/('HeadLayout.json' if root.name=='HeadBodyArt' else 'Layout.json')).read_text(encoding='utf-8-sig'))
dims=[cfg[k] for k in ('Width','Height','Depth')]
scale=[a/b for a,b in zip(dims,[2.5,5,5])]
collision=[a-2*cfg['Inset'] for a in dims]
steel='PaintedMetalColorable'
dark='PaintedMetalDarker'
joint='--joint' in sys.argv
bands=2 if joint and min(dims)<1 else 5
for stage in ['Frame','Assembly','Body','Damaged','Fracture']:
  last=2 if stage in ("Frame","Assembly") or (joint and stage in ("Damaged","Fracture")) else 3
  for lod in range(last+1):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    def box(name,loc,size,mat=steel,tilt=0):
        if lod==last:
            if name=='Base' and loc[1]>0:
                loc=(0,0,0)
                size=(2.48,4.98,4.98)
            elif name!='Guide': return
        if lod==2 and name in ("Stripe","Rim","Rib","Status","Spindle"): return
        if lod>=2: mat=steel
        if lod==1 and mat in ("Chrome","EmissiveGreen"): mat=dark
        x,y,z=[a*b for a,b in zip(loc,scale)]
        size=[a*b for a,b in zip(size,scale)]
        bpy.ops.mesh.primitive_cube_add(size=1,location=(x+.125,-z-.125,y+.125),rotation=(0,tilt,0))
        obj=bpy.context.object
        obj.name=name
        obj.dimensions=(size[0],size[2],size[1])
        bpy.ops.object.transform_apply(location=False,rotation=False,scale=True)
        obj.data.materials.append(bpy.data.materials.get(mat) or bpy.data.materials.new(mat))
        if lod: return
        bevel=obj.modifiers.new('Machined edge','BEVEL')
        bevel.width=min(0.035,min(size)*0.18)
        bevel.segments=2
    # A fixed gland overlaps the first telescoping stage. Use metres independent
    # of the base scaling. At rest the gland nests within the lift head.
    if '--shaft' in sys.argv:
        shaft=float(sys.argv[sys.argv.index('--shaft')+1])
        width=min(min(dims[0],dims[2])*.90,shaft*1.28)
        reach=min(.36,dims[1]*.2)
        def gland(name,offset,height,w,mat):
            box(name,(0,2.5+offset/scale[1],0),(w/scale[0],height/scale[1],w/scale[2]),mat)
        gland('Guide',(reach-.08)/2,reach+.08,width,dark)
        if lod<last:
            gland('Gland',.047,.094,width*1.09,steel)
            gland('Seal',reach-.055,.06,width*1.04,accent)
    broken=stage in ['Damaged','Fracture']
    for side in [-1,1]:
        box('Base',(0,side*2.33,0),(2.46,.32,4.97),dark)
        for end in [-1,1]:
            box('Pillar',(side*1.07,0,end*2.3),(.32,4.42,.32),steel,
                side*.008 if broken and end>0 else 0)
            box('Sill',(0,side*2.12,end*2.32),(2.12,.11,.23),accent)
        if stage!='Frame':
            box('Drive',(side*.62,1.53,0),(.93,1.05,4.2),steel)
            box('Spindle',(side*.62,.67,0),(.42,.86,3.91),'Chrome')
            box('Ram',(0,side*.42-.4,0),(2.16,.29,4.28),accent,math.radians(cfg['DamageTilt']) if broken else 0)
            for i in range(4):
                box('Rib',(side*1.1,-1.56,-1.8+i*1.2),(.16,1.05,.21),steel)
        if stage not in ['Frame','Assembly']:
            for i in range(4):
                if stage=='Fracture' and i==3: continue
                if broken and i in (1,2): continue
                box('Housing',(side*1.15,1.08,-1.54+i*1.03),(.16,1.86,.96),steel)
                box('Stripe',(side*1.236,1.15,-1.54+i*1.03),(.02,.18,.84),accent)
            box('Lower',(side*1.15,-1.53,0),(.16,1.13,4.2),dark)
    if stage not in ['Frame','Assembly'] and lod<2:
        for port in cfg['PortList']:
            face,u,v=port['Face'],port['U'],port['V']
            ratio=port['Size']/1.5
            order={'Front':[0,1,2],'Back':[0,1,2],'Left':[2,1,0],'Right':[2,1,0],'Top':[0,2,1],'Bottom':[0,2,1]}[face]
            sign=-1 if face in ('Front','Left','Bottom') else 1
            def plate(name,du,dv,w,h,t,mat):
                pos=[0]*3
                sz=[0]*3
                for i,a,b in zip(order,[u+du*ratio,v+dv*ratio,sign*(dims[order[2]]/2-t/2-(.015 if name=="Port" else .002))],[w*ratio,h*ratio,t]):
                    pos[i]=a/scale[i]
                    sz[i]=b/scale[i]
                box(name,pos,sz,mat)
            plate('Port',0,0,1.5,1.5,.21,dark)
            for n in [-1,1]:
                plate('Rim',n*.69,0,.12,1.5,.05,accent)
                plate('Rim',0,n*.69,1.26,.12,.05,accent)
            if not broken: plate('Status',0,.37,.74,.16,.04,'EmissiveGreen')
    bpy.ops.object.select_all(action='SELECT')
    bpy.ops.object.convert(target='MESH')
    objects=sorted(bpy.context.selected_objects,key=lambda obj:(round(obj.location.z,1),obj.location.y,obj.location.x))
    if stage=='Body' and lod==0 and cfg['Collider']=='Convex':
        # Build a single closed hull from the actual bevelled body. Preserve the cell anchor.
        import bmesh
        points=[]
        for ob in objects:
            if ob.name in ('Guide','Gland','Seal'): continue  # visual overlap only
            for vert in ob.data.vertices:
                x,y,z=ob.matrix_world@vert.co
                points.append((x-.125,z-.125,-y-.125))
        bm=bmesh.new()
        bounds=[max(abs(p[i]) for p in points) for i in range(3)]
        for p in points:
            bm.verts.new(tuple(.125+p[i]*collision[i]/(2*bounds[i]) for i in range(3)))
        bmesh.ops.convex_hull(bm,input=list(bm.verts))
        bmesh.ops.triangulate(bm,faces=list(bm.faces))
        verts=list({v for f in bm.faces for v in f.verts})
        indices={v:i for i,v in enumerate(verts)}
        hull=[tuple(v.co) for v in verts]
        tris=[indices[v] for f in bm.faces for v in f.verts]
        bm.free()
    groups=bands if broken and lod<last else 1
    slices=[[] for _ in range(groups)]
    for obj in objects: slices[max(0,min(groups-1,int(((obj.location.z-.125)/dims[1]+.5)*groups)))].append(obj)
    for j in range(groups):
        group=slices[j]
        if not group: continue
        bpy.ops.object.select_all(action='DESELECT')
        for obj in group: obj.select_set(True)
        bpy.context.view_layer.objects.active=group[0]
        if len(group)>1: bpy.ops.object.join()
        bpy.ops.object.transform_apply(location=True,rotation=True,scale=True)
        bpy.context.object.name=f'Fracture_{j+1:02}' if groups>1 else stage
        bpy.context.object.data.name=bpy.context.object.name
        if groups>1:
            bpy.context.object['group']=bpy.context.object.name
            bpy.context.object['ColliderMeshGroups']=bpy.context.object.name
    bpy.ops.object.select_all(action='SELECT')
    bpy.ops.export_scene.fbx(filepath=str(root/(stage+(f'_{lod}' if lod else '')+'.fbx')),object_types={'MESH'},use_selection=True,
        axis_forward='-Z',axis_up='Y',apply_unit_scale=True,apply_scale_options='FBX_SCALE_ALL',
        bake_space_transform=True,use_custom_props=True,use_triangles=True,bake_anim=False,mesh_smooth_type='FACE')

# Named box colliders in the VRage glTF physics dialect.
import json
for fragmented in [False, True]:
    count=bands if fragmented else 1
    parts=[]
    nodes=[]
    for i in range(count):
        parts.append(dict(collisionSystems=['System_0'],collideWithSystems=['System_0'],box=dict(size=[collision[0],collision[1]/count,collision[2]])))
        rb=dict(rigidBody=dict(inverseMass=1),collider=i,physicsMaterial=0)
        nodes.append(dict(name=f'Fracture_{i+1:02}' if fragmented else 'Shell',
            translation=[.125,.125+(i-(count-1)*.5)*collision[1]/count,.125],extensions=dict(MSFT_rigid_bodies=rb)))
    ext=dict(MSFT_collision_primitives=dict(colliders=parts),
             MSFT_rigid_bodies=dict(physicsMaterials=[dict(staticFriction=.5,dynamicFriction=.5,restitution=0)]))
    data=dict(asset=dict(version='2.0'),extensionsUsed=list(ext),extensions=ext,scene=0,
        scenes=[dict(nodes=list(range(count)))],nodes=nodes)
    if not fragmented and cfg['Collider']=='Compound':
        parts.clear()
        nodes.clear()
        for i,(x,y,z,w,h,d) in enumerate(cfg['Shapes']):
            parts.append(dict(collisionSystems=['System_0'],collideWithSystems=['System_0'],box=dict(size=[w,h,d])))
            rb=dict(rigidBody=dict(inverseMass=1),collider=i,physicsMaterial=0)
            nodes.append(dict(name=f'Shell_{i:03}',translation=[x+.125,y+.125,z+.125],extensions=dict(MSFT_rigid_bodies=rb)))
        data['scenes'][0]['nodes']=list(range(len(nodes)))
    if not fragmented and cfg['Collider']=='Convex':
        import struct,base64
        positions=b''.join(struct.pack('<3f',*p) for p in hull)
        faces=struct.pack('<%dI'%len(tris),*tris)
        buf=positions+faces
        parts[0].pop('box')
        parts[0]['convex']=dict(mesh=0)
        nodes[0].pop('translation')
        nodes[0]['mesh']=0
        data.update(meshes=[dict(primitives=[dict(attributes=dict(POSITION=0),indices=1,mode=4)])],
          accessors=[dict(bufferView=0,componentType=5126,count=len(hull),type='VEC3',
              min=list(map(min,zip(*hull))),max=list(map(max,zip(*hull)))),
              dict(bufferView=1,componentType=5125,count=len(tris),type='SCALAR')],
          bufferViews=[dict(buffer=0,byteOffset=0,byteLength=len(positions),target=34962),
              dict(buffer=0,byteOffset=len(positions),byteLength=len(faces),target=34963)],
          buffers=[dict(byteLength=len(buf),uri='data:application/octet-stream;base64,'+base64.b64encode(buf).decode())])
    (root/('Pieces.gltf' if fragmented else 'Shell.gltf')).write_text(json.dumps(data))

# Four nested sliding members, authored around the centre of each section.
if '--shaft' in sys.argv:
    outer=float(sys.argv[sys.argv.index('--shaft')+1])
    for i in range(4):
        name=f'Shaft{i+1}'
        width=outer*(1-.14*i)
        length=dims[1]-.02
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.mesh.primitive_cube_add(size=1)
        obj=bpy.context.object
        obj.name=name
        obj.dimensions=(width,width,length)
        bpy.ops.object.transform_apply(location=False,rotation=False,scale=True)
        obj.data.materials.append(bpy.data.materials.new(steel if i%2 else dark))
        bpy.ops.export_scene.fbx(filepath=str(root/(name+'.fbx')),object_types={'MESH'},use_selection=True,
            axis_forward='-Z',axis_up='Y',apply_unit_scale=True,apply_scale_options='FBX_SCALE_ALL',
            bake_space_transform=True,use_custom_props=True,use_triangles=True,bake_anim=False,mesh_smooth_type='FACE')
        shape=dict(collisionSystems=['System_0'],collideWithSystems=['System_0'],box=dict(size=[width,length,width]))
        node=dict(name=name,translation=[0,0,0],extensions=dict(MSFT_rigid_bodies=dict(rigidBody=dict(inverseMass=1),collider=0,physicsMaterial=0)))
        ext['MSFT_collision_primitives']['colliders']=[shape]
        (root/(name+'.gltf')).write_text(json.dumps(dict(asset=dict(version='2.0'),extensionsUsed=list(ext),extensions=ext,scene=0,
            scenes=[dict(nodes=[0])],nodes=[node])))
