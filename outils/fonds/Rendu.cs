// Dessine tout ce que Galet montre (fonds animés, intro, icônes) : rien ne vient d'ailleurs.
//   Rendu.exe <scene> <sortie.mp4> <largeur> <hauteur> <images/s> <secondes> <debit>     une vidéo
//   Rendu.exe <scene> <sortie.png|jpg> <largeur> <hauteur> <instant 0..1>                une image
//   Rendu.exe logo <dossier src> <dossier ressources>                                    icône, logo, planche animée
using System;using System.Collections.Generic;using System.IO;using System.Drawing;using System.Drawing.Drawing2D;using System.Drawing.Imaging;using System.Globalization;using System.Linq;using System.Runtime.InteropServices;using System.Threading.Tasks;
struct C3{public double R,G,B;public C3(double r,double g,double b){R=r;G=g;B=b;}public static C3 X(string h){return new C3(Convert.ToInt32(h.Substring(1,2),16),Convert.ToInt32(h.Substring(3,2),16),Convert.ToInt32(h.Substring(5,2),16));}}
unsafe class Rendu{
const double Tau=Math.PI*2;
static C3 Mx(C3 a,C3 b,double t){t=t<0?0:t>1?1:t;return new C3(a.R+(b.R-a.R)*t,a.G+(b.G-a.G)*t,a.B+(b.B-a.B)*t);}
static double Ss(double a,double b,double x){x=(x-a)/(b-a);x=x<0?0:x>1?1:x;return x*x*(3-2*x);}
static C3 X(string h){return C3.X(h);}
delegate C3 Pix(double x,double y);
static C3 N1=X("#26272A"),N2=X("#17181A"),N3=X("#101112"),NS=X("#060607"),P1=X("#1B1C1E"),P2=X("#6E6E6D"),V1=X("#6F6E6B"),V2=X("#F7F6F2");
static C3 J1=X("#E9E8E5"),J2=X("#DCDBD7"),J3=X("#CBCAC5"),JS=X("#6A6966"),Q1=X("#2C2D30"),Q2=X("#8B8A87"),W1=X("#96958F"),W2=X("#FFFFFF");
// Le galet : lx,ly direction de la lumière, k sa force, vk éclat de la veine
static C3 Gal(double x,double y,bool jour,double lx,double ly,double k,double vk,double amb,double lueur){
 C3 c=jour?Mx(J1,J2,Ss(-.6,.6,y)):Mx(N1,N2,Ss(-.6,.6,y));const double fl=.352;c=Mx(c,jour?J3:N3,Ss(fl-.12,fl+.25,y)*.5);
 if(lueur>0){double gx=x-lx*.75,gy=y-ly*.5;c=Mx(c,jour?W2:P2,lueur*Math.Exp(-(gx*gx+gy*gy)*2.6));}
 {double dx=(x-.05-lx*-.06)/.50,dy=(y-fl+.004)/.045;c=Mx(c,jour?JS:NS,.72*Math.Exp(-(dx*dx*dx*dx+dy*dy)));}
 const double r=-.06,p=2.25;double co=Math.Cos(r),si=Math.Sin(r),X0=(x*co-(y-.06)*si)/.42,Y0=(x*si+(y-.06)*co)/.315,ax=Math.Abs(X0),ay=Math.Abs(Y0);if(ax>1.05||ay>1.05)return c;
 double e=Math.Pow(ax,p)+Math.Pow(ay,p);if(e>1.02)return c;double h=Math.Sqrt(1-Math.Min(.999,e));double nx=X0*Math.Pow(ax,p-2),ny=Y0*Math.Pow(ay,p-2),nz=h*.95+.08,l=Math.Sqrt(nx*nx+ny*ny+nz*nz);nx/=l;ny/=l;nz/=l;
 double L=Math.Max(0,nx*lx+ny*ly+nz*.52);L=amb+k*L+.10*k*Math.Max(0,ny)*nz;C3 q=Mx(jour?Q1:P1,jour?Q2:P2,L);
 double vy=.44-.60*X0-.25*X0*X0+.012*Math.Sin(X0*9)+.006*Math.Sin(X0*23),w=.062+.01*Math.Sin(X0*5+1),v=1-Ss(w-.012,w+.012,Math.Abs(Y0-vy));if(v>0)q=Mx(q,Mx(jour?W1:V1,jour?W2:V2,L*1.05),v*vk);
 return Mx(q,c,Ss(.992,1.004,e));}
static double Bd(double q,double a,double z,double b){return Ss(a-b,a+b,q)*(1-Ss(z-b,z+b,q));}
static double[][] Fe=Enumerable.Range(0,26).Select(i=>{var r=new Random(i*77+5);double u=i/25.0;return new[]{-.75+u*1.25+(r.NextDouble()-.5)*.16,-.62+u*.62+(r.NextDouble()-.5)*.36,.055+r.NextDouble()*.05,.5+r.NextDouble()*1.3,r.NextDouble()*Tau,r.Next(1,3)};}).ToArray();
// Lumière d'une fenêtre sur un mur, avec l'ombre d'une branche qui bouge
static C3 Fen(double x,double y,double t,C3 s1,C3 s2,C3 l1,C3 l2,double kx,double sc,double ox){
 double X1=(x-ox-kx*(y+.02))/sc,Y1=(y+.02)/sc,b=.012+.05*Math.Max(0,Y1+.4),m=0;double mx=Math.Max(Bd(X1,-.42,-.03,b),Bd(X1,.03,.42,b));if(mx>0){m=Bd(Y1,-.62,-.23,b)+Bd(Y1,-.17,.22,b)+Bd(Y1,.28,.67,b);m*=Bd(X1,-.42,-.03,b)+Bd(X1,.03,.42,b);}
 if(m>0){double o=1;foreach(var f in Fe){double sw=Math.Sin(Tau*f[5]*t+f[4]),dx=X1-f[0]-.022*sw-.012*Math.Sin(Tau*t),dy=Y1-f[1]-.012*Math.Cos(Tau*f[5]*t+f[4]);if(dx*dx+dy*dy>.05)continue;double a=f[3]+.16*sw,c=Math.Cos(a),s=Math.Sin(a),U=(dx*c+dy*s)/(f[2]*1.55),V=(-dx*s+dy*c)/(f[2]*.5*(1-.35*Math.Min(1,Math.Abs(U))));o*=1-.62*(1-Ss(.45,1.5,Math.Sqrt(U*U+V*V)));}m*=o;}
 return Mx(Mx(s1,s2,Ss(-.8,.8,x*.6+y)),Mx(l1,l2,Ss(-.6,.7,Y1)),m*(.96-.22*Ss(-.3,.8,Y1)));}
static C3 A1=X("#9DB3D3"),A2=X("#7088B4"),A3=X("#FFF8E6"),A4=X("#FFE3B0"),B1=X("#2B2447"),B2=X("#18152B"),B3=X("#FFC36B"),B4=X("#F2643D");
// Dunes : des vagues de sable superposées qui respirent
static C3 D0=X("#E9D9C6"),D1=X("#C79C7E"),DS=X("#FFF3DF");static C3[] Dc=new[]{"#D3AF92","#BD8F74","#9A6E5C","#6E4C47","#432F33","#221B20"}.Select(X).ToArray();
static C3 Dun(double x,double y,double t){double sx=x-.36,sy=y+.2,sd=Math.Sqrt(sx*sx+sy*sy);C3 c=Mx(D0,D1,Ss(-.55,.2,y));c=Mx(c,DS,.75*Math.Exp(-sd*sd*9));c=Mx(c,DS,1-Ss(.074,.077,sd));
 for(int i=0;i<6;i++){double a=.022+.013*i,k=2.1-.17*i,ph=i*1.9,q=-.12+.115*i+a*Math.Sin(k*x*2+ph+.55*Math.Sin(Tau*t+i))+a*.55*Math.Sin(k*x*3.7-ph*2+.7*Math.Sin(Tau*t+i*2.3));double d=y-q;if(d<-.002)continue;
  C3 s=Mx(Dc[i],i<5?Dc[i+1]:NS,Ss(0,.34,d)*.8);s=Mx(s,DS,.30*(1-i*.13)*Math.Exp(-d*26)*Math.Exp(-(x-.36)*(x-.36)*1.6));c=Mx(c,s,Ss(-.0009,.0009,d));}return c;}
static Pix Scene(string n,double t){double a=Tau*t;
 if(n=="nuit")return(x,y)=>Gal(x,y,false,.62*Math.Sin(a)-.08,-.72+.10*Math.Cos(a),.84,1,.16,.16);
 if(n=="jour")return(x,y)=>Gal(x,y,true,-.42,-.74,.84,1,.16,0);
 if(n=="fenetre")return(x,y)=>Fen(x,y,t,A1,A2,A3,A4,.55,.72,.12);
 if(n=="soir")return(x,y)=>Fen(x,y,.2,B1,B2,B3,B4,1.05,.62,.1);
 if(n=="dunes")return(x,y)=>Dun(x,y,t);
 if(n=="intro"){double s=t*5,k=Ss(.1,2.6,s),z=1.10-.10*(1-Math.Pow(1-Math.Min(1,s/4.6),3)),u=Ss(.2,4.4,s),v=Ss(.7,2.4,s);
  return(x,y)=>{var c=Gal((x-.36)*z,(y-.0)*z,false,.85-1.3*u,-.62-.1*u,.84*k,.12+.88*v,.03+.13*k,.16*k);return Mx(NS,c,Ss(0,.8,s));};}
 throw new Exception("scene inconnue");}
static float[] Gr=Grain();static float[] Grain(){var r=new Random(3);return Enumerable.Range(0,1<<16).Select(i=>(float)((r.NextDouble()+r.NextDouble()-1)*1.6)).ToArray();}
static void Draw(string n,double t,int W,int H,float[] o){var f=Scene(n,t);Parallel.For(0,H,j=>{int k=j*W*3;double y=(j+.5-H/2.0)/H;int g=(j*7919)&65535;for(int i=0;i<W;i++,k+=3){C3 c=f((i+.5-W/2.0)/H,y);float e=Gr[(g+i)&65535];o[k]=(float)c.R+e;o[k+1]=(float)c.G+e;o[k+2]=(float)c.B+e;}});}
static byte Cl(double v){return v<0?(byte)0:v>255?(byte)255:(byte)(v+.5);}
static void Save(Bitmap b,string f){if(f.EndsWith(".jpg")){var p=new EncoderParameters(1);p.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,94L);b.Save(f,ImageCodecInfo.GetImageEncoders().First(c=>c.MimeType=="image/jpeg"),p);}else b.Save(f,ImageFormat.Png);}
static void Main(string[] A){var ci=CultureInfo.InvariantCulture;if(A[0]=="logo"){Logo(A[1],A[2]);return;}
 int W=int.Parse(A[2]),H=int.Parse(A[3]);var o=new float[W*H*3];
 if(!A[1].EndsWith(".mp4")){if(A[0].EndsWith(".rgba")){var q=File.ReadAllBytes(A[0]);for(int i=0;i<W*H;i++)for(int z=0;z<3;z++)o[i*3+z]=q[i*4+z];}else Draw(A[0],double.Parse(A[4],ci),W,H,o);var b=new Bitmap(W,H,PixelFormat.Format24bppRgb);var d=b.LockBits(new Rectangle(0,0,W,H),ImageLockMode.WriteOnly,b.PixelFormat);for(int j=0;j<H;j++){byte*p=(byte*)d.Scan0+j*d.Stride;for(int i=0;i<W;i++){int k=(j*W+i)*3;p[i*3]=Cl(o[k+2]);p[i*3+1]=Cl(o[k+1]);p[i*3+2]=Cl(o[k]);}}b.UnlockBits(d);Save(b,A[1]);return;}
 int fps=int.Parse(A[4]);int M=(int)(fps*double.Parse(A[5],ci));uint br=uint.Parse(A[6]);MF.MFStartup(0x20070,0);
 IntPtr at,wr,mo,mi;uint ix;MF.MFCreateAttributes(out at,2);MF.SetU(at,MF.HwT,1);MF.Ck(MF.MFCreateSinkWriterFromURL(A[1],IntPtr.Zero,at,out wr),"sink");
 Func<string,IntPtr> mt=s=>{IntPtr m;MF.MFCreateMediaType(out m);MF.SetG(m,MF.Major,MF.Video);MF.SetG(m,MF.Sub,MF.Fcc(s));MF.SetL(m,MF.Size,((ulong)W<<32)|(uint)H);MF.SetL(m,MF.Rate,((ulong)fps<<32)|1);MF.SetL(m,MF.Par,(1UL<<32)|1);MF.SetU(m,MF.Inter,2);return m;};
 mo=mt("H264");MF.SetU(mo,MF.Bps,br);MF.SetU(mo,MF.Prof,100);MF.Ck(MF.F<MF.AS>(wr,3)(wr,mo,out ix),"AddStream");mi=mt("NV12");MF.SetU(mi,MF.Stride,(uint)W);MF.Ck(MF.F<MF.IT>(wr,4)(wr,ix,mi,IntPtr.Zero),"InputType");MF.Ck(MF.F<MF.V>(wr,5)(wr),"Begin");
 var nv=new byte[W*H*3/2];var flux=A[0]=="flux"?Console.OpenStandardInput():null;var br4=new byte[W*H*4];for(int k=0;k<M;k++){
  if(flux!=null){int lu=0,rd;while(lu<br4.Length&&(rd=flux.Read(br4,lu,br4.Length-lu))>0)lu+=rd;if(lu<br4.Length)break;Parallel.For(0,H,j=>{for(int i=j*W;i<(j+1)*W;i++){o[i*3]=br4[i*4];o[i*3+1]=br4[i*4+1];o[i*3+2]=br4[i*4+2];}});}else Draw(A[0],(double)k/M,W,H,o);
  Parallel.For(0,H/2,j=>{for(int r=0;r<2;r++){int q=(2*j+r)*W;for(int i=0;i<W;i++){int z=(q+i)*3;nv[q+i]=Cl(16+(.2126*o[z]+.7152*o[z+1]+.0722*o[z+2])*219/255);}}
   for(int i=0;i<W;i+=2){int z=(2*j*W+i)*3,z2=z+W*3;double R=(o[z]+o[z+3]+o[z2]+o[z2+3])/4,G=(o[z+1]+o[z+4]+o[z2+1]+o[z2+4])/4,B=(o[z+2]+o[z+5]+o[z2+2]+o[z2+5])/4,Y=.2126*R+.7152*G+.0722*B;int u=W*H+j*W+i;nv[u]=Cl(128+(B-Y)/1.8556*224/255);nv[u+1]=Cl(128+(R-Y)/1.5748*224/255);}});
  IntPtr s,b,p;int mx,cl;MF.MFCreateSample(out s);MF.MFCreateMemoryBuffer(nv.Length,out b);MF.F<MF.Lk>(b,3)(b,out p,out mx,out cl);Marshal.Copy(nv,0,p,nv.Length);MF.F<MF.V>(b,4)(b);MF.F<MF.SI>(b,6)(b,nv.Length);MF.F<MF.AP>(s,42)(s,b);long a0=k*10000000L/fps,a1=(k+1)*10000000L/fps;MF.F<MF.SQ>(s,36)(s,a0);MF.F<MF.SQ>(s,38)(s,a1-a0);MF.Ck(MF.F<MF.WS>(wr,6)(wr,ix,s),"Write");Marshal.Release(b);Marshal.Release(s);}
 MF.Ck(MF.F<MF.V>(wr,11)(wr),"Finalize");Console.WriteLine(A[1]+" "+new FileInfo(A[1]).Length/1024+" Ko");}
// ---- Logo
static Bitmap Tile(int s,double de,double a,bool round){int q=s*4;var b=new Bitmap(q,q,PixelFormat.Format32bppArgb);var fond=Color.FromArgb(0x1C,0x1D,0x1F);using(var g=Graphics.FromImage(b)){g.SmoothingMode=SmoothingMode.AntiAlias;float d=q*.46f;
  using(var p=new GraphicsPath()){if(round){p.AddArc(0,0,d,d,180,90);p.AddArc(q-d,0,d,d,270,90);p.AddArc(q-d,q-d,d,d,0,90);p.AddArc(0,q-d,d,d,90,90);p.CloseFigure();}else p.AddRectangle(new Rectangle(0,0,q,q));using(var br=new SolidBrush(fond))g.FillPath(br,p);}
  // Le G : un seul trait, contour de galet (superellipse), puis la barre. de et a : la partie dessinée du trait, de 0 à 1.
  if(a-de>.002){float k=q/100f*.68f;g.TranslateTransform(q*.5f,q*.5f);g.ScaleTransform(k,k);var l=new List<PointF>();for(int i=0;i<=160;i++){double u=(40+2*i)*Math.PI/180,c=Math.Cos(u),n=Math.Sin(u);l.Add(new PointF((float)(37*Math.Sign(c)*Math.Pow(Math.Abs(c),2/2.4)),(float)(-31*Math.Sign(n)*Math.Pow(Math.Abs(n),2/2.4))));}l[160]=new PointF(37,0);l.Add(new PointF(6,0));
   var cu=new double[l.Count];for(int i=1;i<l.Count;i++)cu[i]=cu[i-1]+Math.Sqrt(Math.Pow(l[i].X-l[i-1].X,2)+Math.Pow(l[i].Y-l[i-1].Y,2));double L=cu[l.Count-1];Func<double,PointF> at=v=>{v=Math.Max(0,Math.Min(L,v*L));int i=1;while(i<l.Count-1&&cu[i]<v)i++;float f=(float)((v-cu[i-1])/(cu[i]-cu[i-1]));return new PointF(l[i-1].X+f*(l[i].X-l[i-1].X),l[i-1].Y+f*(l[i].Y-l[i-1].Y));};
   var m=new List<PointF>{at(de)};for(int i=0;i<l.Count;i++)if(cu[i]>de*L+.01&&cu[i]<a*L-.01)m.Add(l[i]);m.Add(at(a));using(var pen=new Pen(Color.FromArgb(0xEC,0xEB,0xE8),17){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})g.DrawLines(pen,m.ToArray());}}
 var o=new Bitmap(s,s,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(o)){g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;g.CompositingQuality=CompositingQuality.HighQuality;using(var ia=new ImageAttributes()){ia.SetWrapMode(WrapMode.TileFlipXY);g.DrawImage(b,new Rectangle(0,0,s,s),0,0,q,q,GraphicsUnit.Pixel,ia);}}b.Dispose();return o;}
static double E(double x){x=Math.Max(0,Math.Min(1,x));return x*x*x*(x*(x*6-15)+10);}
static void Logo(string src,string res){Tile(512,0,1,false).Save(src+"/logo.png",ImageFormat.Png);
 var sz=new[]{256,128,64,48,32,24,16};var d=sz.Select(s=>{var m=new MemoryStream();Tile(s,0,1,true).Save(m,ImageFormat.Png);return m.ToArray();}).ToArray();
 using(var w=new BinaryWriter(File.Create(src+"/galet.ico"))){w.Write((short)0);w.Write((short)1);w.Write((short)sz.Length);int at=6+16*sz.Length;for(int i=0;i<sz.Length;i++){byte v=(byte)(sz[i]%256);w.Write(v);w.Write(v);w.Write((byte)0);w.Write((byte)0);w.Write((short)1);w.Write((short)32);w.Write(d[i].Length);w.Write(at);at+=d[i].Length;}foreach(var x in d)w.Write(x);}
 var o=new Bitmap(18*128,12*128,PixelFormat.Format24bppRgb);using(var g=Graphics.FromImage(o))for(int i=0;i<216;i++){double de=E((i-120)/26.0),a=1;if(i>=150){de=0;a=E((i-150)/40.0);}using(var x=Tile(128,de,a,false))g.DrawImage(x,new Rectangle(i%18*128,i/18*128,128,128));}
 Save(o,res+"/logo-anime.jpg");}
}
