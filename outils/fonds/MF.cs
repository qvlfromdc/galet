using System;using System.Runtime.InteropServices;
public unsafe static class MF{
[DllImport("mfplat.dll")]public static extern int MFStartup(uint v,uint f);
[DllImport("mfplat.dll")]public static extern int MFCreateAttributes(out IntPtr a,uint n);
[DllImport("mfplat.dll")]public static extern int MFCreateMediaType(out IntPtr a);
[DllImport("mfplat.dll")]public static extern int MFCreateSample(out IntPtr a);
[DllImport("mfplat.dll")]public static extern int MFCreateMemoryBuffer(int n,out IntPtr a);
[DllImport("mfreadwrite.dll",CharSet=CharSet.Unicode)]public static extern int MFCreateSourceReaderFromURL(string u,IntPtr a,out IntPtr r);
[DllImport("mfreadwrite.dll",CharSet=CharSet.Unicode)]public static extern int MFCreateSinkWriterFromURL(string u,IntPtr bs,IntPtr a,out IntPtr r);
public static T F<T>(IntPtr o,int i){return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o),i*IntPtr.Size),typeof(T));}
public static void Ck(int h,string w){if(h<0)throw new Exception(w+" 0x"+h.ToString("X8"));}
public delegate int SG(IntPtr t,ref Guid k,ref Guid v);public delegate int SU(IntPtr t,ref Guid k,uint v);public delegate int SL(IntPtr t,ref Guid k,ulong v);public delegate int GL(IntPtr t,ref Guid k,out ulong v);public delegate int GU(IntPtr t,ref Guid k,out uint v);
public delegate int SetT(IntPtr t,uint s,IntPtr r,IntPtr m);public delegate int GetT(IntPtr t,uint s,out IntPtr m);public delegate int Rd(IntPtr t,uint s,uint c,out uint a,out uint fl,out long ts,out IntPtr sm);
public delegate int OutP(IntPtr t,out IntPtr b);public delegate int Lk(IntPtr t,out IntPtr p,out int mx,out int cur);public delegate int V(IntPtr t);public delegate int SI(IntPtr t,int v);public delegate int SQ(IntPtr t,long v);public delegate int AP(IntPtr t,IntPtr p);public delegate int SP(IntPtr t,uint s,bool on);
public delegate int AS(IntPtr t,IntPtr m,out uint i);public delegate int IT(IntPtr t,uint i,IntPtr m,IntPtr e);public delegate int WS(IntPtr t,uint i,IntPtr s);
public static Guid G(string s){return new Guid(s);}
public static Guid Fcc(string s){return new Guid(BitConverter.ToInt32(System.Text.Encoding.ASCII.GetBytes(s),0),0,0x10,0x80,0,0,0xaa,0,0x38,0x9b,0x71);}
public static Guid Major=G("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),Sub=G("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),Size=G("1652c33d-d6b2-4012-b834-72030849a37d"),Rate=G("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),Video=Fcc("vids"),Par=G("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),Inter=G("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),Bps=G("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),Stride=G("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),Prof=G("ad76a80b-2d5c-4e0b-b375-64e520137036"),HwT=G("a634a91c-822b-41b9-a494-4de4643612b0"),Vid32=G("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"),Adv=G("f81da2c0-b537-4672-a8b2-a681b17307a3");
public static void SetG(IntPtr o,Guid k,Guid v){Ck(F<SG>(o,24)(o,ref k,ref v),"SetG");}
public static void SetU(IntPtr o,Guid k,uint v){Ck(F<SU>(o,21)(o,ref k,v),"SetU");}
public static void SetL(IntPtr o,Guid k,ulong v){Ck(F<SL>(o,22)(o,ref k,v),"SetL");}
public static ulong GetL(IntPtr o,Guid k){ulong v;F<GL>(o,8)(o,ref k,out v);return v;}
public class Reader{IntPtr r;public int W,H,PitchH;public double Fps;public ulong RateV;
 public Reader(string f){MFStartup(0x20070,0);Ck(MFCreateSourceReaderFromURL(f,IntPtr.Zero,out r),"open");
  Ck(F<SP>(r,4)(r,0xFFFFFFFE,false),"sel");Ck(F<SP>(r,4)(r,0xFFFFFFFC,true),"sel2");
  IntPtr m;MFCreateMediaType(out m);SetG(m,Major,Video);SetG(m,Sub,Fcc("NV12"));Ck(F<SetT>(r,7)(r,0xFFFFFFFC,IntPtr.Zero,m),"NV12");Info();}
 void Info(){IntPtr c;Ck(F<GetT>(r,6)(r,0xFFFFFFFC,out c),"cur");ulong s=GetL(c,Size);W=(int)(s>>32);H=(int)(uint)s;RateV=GetL(c,Rate);Fps=(double)(RateV>>32)/(uint)RateV;Marshal.Release(c);}
 public delegate void Fr(byte* p,int len,long ts);
 public bool Next(Fr cb){for(;;){uint a,fl;long ts;IntPtr s;Ck(F<Rd>(r,9)(r,0xFFFFFFFC,0,out a,out fl,out ts,out s),"read");if((fl&0x20)!=0)Info();if(s==IntPtr.Zero){if((fl&2)!=0)return false;continue;}
  IntPtr b;Ck(F<OutP>(s,41)(s,out b),"contig");IntPtr p;int mx,cur;Ck(F<Lk>(b,3)(b,out p,out mx,out cur),"lock");try{cb((byte*)p,cur,ts);}finally{F<V>(b,4)(b);Marshal.Release(b);Marshal.Release(s);}return true;}}
}}
