.assembly extern mscorlib { .ver 4:0:0:0 .publickeytoken = (B7 7A 5C 56 19 34 E0 89) }
.assembly MuseDashAsioHook { .ver 1:0:0:0 }
.module MuseDashAsioHook.dll
.imagebase 0x0000000180000000
.file alignment 0x00000200
.stackreserve 0x0000000000100000
.subsystem 0x0003
.corflags 0x00000000

.vtfixup [1] int64 fromunmanaged at VT_01
.data VT_01 = int64(0)

.class public auto ansi abstract sealed MuseDashAsioHookExport extends [mscorlib]System.Object {
    .method public static uint32 modopt([mscorlib]System.Runtime.CompilerServices.CallConvStdcall) InitWasapiHook(void* param) cil managed {
        .vtentry 1 : 1
        .export [1] as InitWasapiHook
        .maxstack 6
        .locals init (
            [0] string dir,
            [1] string corePath,
            [2] uint8[] rawAsm,
            [3] class [mscorlib]System.Reflection.Assembly asm,
            [4] class [mscorlib]System.Type t,
            [5] class [mscorlib]System.Reflection.MethodInfo m,
            [6] object[] args,
            [7] uint32 res
        )
        .try {
            call class [mscorlib]System.Reflection.Assembly [mscorlib]System.Reflection.Assembly::GetExecutingAssembly()
            callvirt instance string [mscorlib]System.Reflection.Assembly::get_Location()
            call string [mscorlib]System.IO.Path::GetDirectoryName(string)
            stloc.0
            ldloc.0
            ldstr "MuseDashAsioHookCore.dll"
            call string [mscorlib]System.IO.Path::Combine(string, string)
            stloc.1
            // Load from byte[] instead of LoadFrom(path) to bypass CAS/MOTW 0x80131515 and avoid file locks
            ldloc.1
            call uint8[] [mscorlib]System.IO.File::ReadAllBytes(string)
            stloc.2
            ldloc.2
            call class [mscorlib]System.Reflection.Assembly [mscorlib]System.Reflection.Assembly::Load(uint8[])
            stloc.3
            ldloc.3
            ldstr "MuseDashAsioHook.HookMain"
            callvirt instance class [mscorlib]System.Type [mscorlib]System.Reflection.Assembly::GetType(string)
            stloc.s 4
            ldloc.s 4
            ldstr "Init"
            callvirt instance class [mscorlib]System.Reflection.MethodInfo [mscorlib]System.Type::GetMethod(string)
            stloc.s 5
            ldc.i4.1
            newarr [mscorlib]System.Object
            stloc.s 6
            ldloc.s 6
            ldc.i4.0
            ldarg.0
            newobj instance void [mscorlib]System.IntPtr::.ctor(void*)
            box [mscorlib]System.IntPtr
            stelem.ref
            ldloc.s 5
            ldnull
            ldloc.s 6
            callvirt instance object [mscorlib]System.Reflection.MethodBase::Invoke(object, object[])
            unbox.any [mscorlib]System.UInt32
            stloc.s 7
            leave.s DONE
        } catch [mscorlib]System.Exception {
            pop
            ldc.i4 0xE100
            stloc.s 7
            leave.s DONE
        }
    DONE:
        ldloc.s 7
        ret
    }
}
