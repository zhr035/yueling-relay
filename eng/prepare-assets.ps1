. (Join-Path $PSScriptRoot 'common.ps1')
Add-Type -AssemblyName System.Drawing
if (-not ('RelayArtwork' -as [type])) {
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;

public static class RelayArtwork {
    static int Distance(Color c, Color bg) {
        return Math.Max(Math.Abs(c.R-bg.R),Math.Max(Math.Abs(c.G-bg.G), Math.Abs(c.B-bg.B)));
    }
    static int Channel(int c, int b, double a) {
        return (int)Math.Min(255,Math.Max(0,b+(c-b)/a));
    }
    public static void Prepare(string root) {
        using (var source = new Bitmap(Path.Combine(root,"assets/branding/yueling-source.png")))
        using (var input = new Bitmap(source.Width,source.Height,PixelFormat.Format32bppArgb)) {
            using (var g=Graphics.FromImage(input)) g.DrawImageUnscaled(source,0,0);
            int w=input.Width, h=input.Height;
            Color bg=input.GetPixel(0,0);
            // Look up from the bottom for the isolated dark shadow, then its blank separator.
            bool found=false;
            while (h>0) {
                int max=0;
                for(int x=0;x<w;x++) max=Math.Max(max,Distance(input.GetPixel(x,h-1),bg));
                if(max>150) found=true;
                if(found && max<6) break;
                h--;
            }
            if(h==0) throw new InvalidDataException("Missing shadow separator");
            var q=new Queue<Point>();
            bool[,] outside=new bool[w,h];
            Action<int,int> visit=(x,y)=>{
                if(x<0 || y<0 || x>=w || y>=h || outside[x,y]) return;
                if(Distance(input.GetPixel(x,y),bg)>30) return;
                outside[x,y]=true;
                q.Enqueue(new Point(x,y));
            };
            for(int x=0;x<w;x++){visit(x,0);visit(x,h-1);}
            for(int y=0;y<h;y++){visit(0,y);visit(w-1,y);}
            while(q.Count>0){
                Point p=q.Dequeue();
                visit(p.X-1,p.Y); visit(p.X+1,p.Y); visit(p.X,p.Y-1); visit(p.X,p.Y+1);
            }
            int l=w,t=h,r=0,b=0;
            for(int y=0;y<h;y++) for(int x=0;x<w;x++){
                Color c=input.GetPixel(x,y);
                if(outside[x,y]){
                    int d=Distance(c,bg);
                    if(d<13){input.SetPixel(x,y,Color.Transparent);continue;}
                    double a=d/155.0;
                    input.SetPixel(x,y,Color.FromArgb((int)(255*a),Channel(c.R,bg.R,a),Channel(c.G,bg.G,a),Channel(c.B,bg.B,a)));
                }
                l=Math.Min(l,x); t=Math.Min(t,y); r=Math.Max(r,x); b=Math.Max(b,y);
            }
            var png=ImageFormat.Png;
            using(var full=input.Clone(Rectangle.FromLTRB(l-4,t-4,r+5,b+5),PixelFormat.Format32bppArgb))
            {
                if(full.GetPixel(0,0).A!=0 || full.GetPixel(full.Width/2,full.Height*2/3).A!=255)
                    throw new InvalidDataException("Unexpected alpha in the margin or dress");
                full.Save(Path.Combine(root,"web/public/yueling-mascot.png"),png);
            }
            // Head and horns occupy the top 84 source pixels.
            using(var face=new Bitmap(106,106)){
                using(var g=Graphics.FromImage(face)) g.DrawImageUnscaledAndClipped(input,
                    new Rectangle(53-(l+r)/2,10-t,w,t+85));
                for(int y=76;y<106;y++) for(int x=0;x<106;x++)
                    if(Math.Pow((x-53)/51.0,2)+Math.Pow((y-55)/41.0,2)>1)
                        face.SetPixel(x,y,Color.Transparent);
                face.Save(Path.Combine(root,"web/public/yueling-avatar.png"),png);
                using(var writer=new BinaryWriter(File.Create(Path.Combine(root,"src/YueLingRelay.Desktop/Assets/yueling.ico")))){
                    int[] sizes={16,24,32,48,64,256};
                    writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
                    var frames=new List<byte[]>();
                    int offset=6+16*sizes.Length;
                    foreach(int n in sizes) using(var bmp=new Bitmap(n,n)) using(var stream=new MemoryStream()){
                        using(var g=Graphics.FromImage(bmp)){
                            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                            g.DrawImage(face,0,0,n,n);
                        }
                        bmp.Save(stream,png); frames.Add(stream.ToArray());
                        writer.Write((byte)n);writer.Write((byte)n);writer.Write((short)0);
                        writer.Write((short)1);writer.Write((short)32);
                        writer.Write((int)stream.Length);writer.Write(offset);offset+=(int)stream.Length;
                    }
                    foreach(var bytes in frames)writer.Write(bytes);
                }
            }
        }
    }
}
"@
}
[RelayArtwork]::Prepare($repoRoot)
