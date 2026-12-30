"""Decode FBX with Blender's importer, retaining UVs and local base-colour maps."""
import bpy, sys, struct, pathlib
from mathutils import Vector
source, target, texture, accent = sys.argv[sys.argv.index("--")+1:]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=source, use_image_search=False, use_anim=False)
materials = list(bpy.data.materials)
objects = [o for o in bpy.context.scene.objects if o.type=='MESH']
points = [o.matrix_world@v.co for o in objects for v in o.data.vertices]
if not points or len(points)>1500000: raise ValueError("Empty or excessive FBX")
center = Vector([(max(axis)+min(axis))/2 for axis in zip(*points)])
with open(target,'wb') as out:
    def put(fmt,*args): out.write(struct.pack('<'+fmt,*args))
    put('i',len(materials)+1)
    put('iiI',1,1,0xff879daa)
    for mat in materials:
        image=None
        if mat.node_tree:
            for node in mat.node_tree.nodes:
                if node.type=='BSDF_PRINCIPLED':
                    for link in node.inputs['Base Color'].links:
                        if link.from_node.type=='TEX_IMAGE': image=link.from_node.image
        if texture and (mat.name==accent or not any(m.name==accent for m in materials)):
            image=bpy.data.images.load(texture)
        if image and min(image.size)>0:
            w,h=image.size
            factor=min(1,512/max(w,h))
            w,h=max(1,int(w*factor)),max(1,int(h*factor))
            if factor<1: image.scale(w,h)
            put('ii',w,h)
            pixels=image.pixels[:]
            def srgb(c):return int(max(0,min(255,255*(1.055*max(0,c)**(1/2.4)-.055))))
            out.write(bytes(v for i in range(0,len(pixels),4) for v in (srgb(pixels[i+2]),srgb(pixels[i+1]),srgb(pixels[i]),255)))
        else:
            rgb={'PaintedMetalDarker':0x47617a,'PaintedMetalYellow':0xedaa33,'EmissiveGreen':0x30ef99,'Chrome':0xbdd1d8}.get(mat.name,0x9eb2c5)
            put('iiI',1,1,0xff000000|rgb)
    for obj in objects:
        mesh=obj.data
        mesh.calc_loop_triangles()
        uv=mesh.uv_layers.active
        for tri in mesh.loop_triangles:
            m=mesh.materials[tri.material_index] if mesh.materials else None
            put('i',materials.index(m)+1 if m else 0)
            for index in tri.loops:
                x,y,z=obj.matrix_world@mesh.vertices[mesh.loops[index].vertex_index].co-center
                u,v=uv.data[index].uv if uv else (x,z)
                put('5f',x,z,-y,u,v)
