using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace BugPet
{
    sealed class MikanAnimation : IDisposable
    {
        internal const double WaveDuration=1.15;
        readonly Bitmap[] frames=new Bitmap[19];
        readonly Random random=new Random();
        double next=4.5, started;
        int action=-1, last=-1;
        internal static readonly string[] Names={"伸懒腰","打个盹","抱尾巴","跳跳舞"};

        // Frame numbers refer to the idle sheet. Durations are in seconds.
        static readonly int[][] poses={
            new[]{0,1,2,3,2,1,0},
            new[]{4,5,6,7,6,7,6,5,4,1,2,3,1,0},
            new[]{8,9,8,9,10,11,10,11,10,9,8},
            new[]{12,13,12,15,12,14,12,15,12,13,12,14,12}
        };
        static readonly double[][] holds={
            new[]{.26,.35,.55,.94,.45,.28,.22},
            new[]{.78,.32,.66,2.85,.36,3.4,.72,.24,.5,.25,.43,.7,.28,.16},
            new[]{.58,.28,.37,.29,.54,.86,.3,.91,.32,.24,.25},
            new[]{.25,.35,.18,.35,.17,.46,.26,.35,.18,.35,.17,.46,.24}
        };

        public MikanAnimation(Image artwork)
        {
            int cell=artwork.Width/3;
            for(int n=0;n<3;n++) Load(artwork,n,new Rectangle(n*cell,0,cell,artwork.Height));
            using(var stream=typeof(MikanAnimation).Assembly.GetManifestResourceStream("BugPet.idle.png"))
            using(var sheet=Image.FromStream(stream))
            {
                // Place the planted shoe, rather than the head, at the pivot of each pose.
                int[] center={161,475,778,1077,158,475,783,1100,157,465,785,1097,162,468,772,1098};
                int[] top={0,313,621,935};
                int[] bottom={307,618,932,1246};
                for(int n=0;n<16;n++)
                {
                    int y=top[n/4],h=bottom[n/4]-y;
                    Load(sheet,n+3,new Rectangle(center[n]-h/2,y,h,h));
                }
            }
        }

        void Load(Image source,int index,Rectangle rect)
        {
            frames[index]=new Bitmap(300,300,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(frames[index]))
            {
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.Half;
                g.DrawImage(source,new Rectangle(0,0,300,300),rect,GraphicsUnit.Pixel);
            }
        }

        internal void Start(int index,double now)
        {
            action=last=index;
            started=now;
        }

        internal int IdlePose(double now,bool busy,out double phase)
        {
            phase=0;
            if(busy) { action=-1; next=now+4.5; return -1; }
            if(action<0 && now>=next)
            {
                int pick=random.Next(last<0?4:3);
                if(last>=0 && pick>=last) pick++;
                Start(pick,now);
            }
            if(action<0) return -1;
            double elapsed=now-started;
            for(int i=0;i<holds[action].Length;i++)
            {
                double duration=holds[action][i];
                if(elapsed<duration) {
                    phase=elapsed/duration;
                    return poses[action][i];
                }
                elapsed-=duration;
            }
            action=-1;
            next=now+6+random.NextDouble()*9;
            return -1;
        }

        public void Draw(Graphics canvas,int side,double seconds,double sinceGreeting,bool busy)
        {
            var state=canvas.Save();
            double cycle=seconds%8.3;
            bool blink=(cycle>2.62 && cycle<2.83) || (cycle>6.4 && cycle<6.57) || (cycle>6.73 && cycle<6.89);
            bool hello=sinceGreeting>=0 && sinceGreeting<WaveDuration;
            double p;
            int pose=IdlePose(seconds,busy || hello,out p);
            double wave=hello ? sinceGreeting/WaveDuration : 0;
            double hop=Math.Abs(Math.Sin(wave*Math.PI*2))*Math.Sin(wave*Math.PI)*6;
            double tilt=1.15*Math.Sin(seconds*1.45)+3*Math.Sin(wave*Math.PI*4);
            double offset=0;
            double beat=Math.Sin(Math.PI*p);
            if(pose==14) hop=9*4*p*(1-p);
            if(pose==13 || pose==15) {
                offset=(pose==13?-1:1)*5*beat;
                tilt=-offset*.65;
            }
            if(pose==7) {
                tilt=.8*Math.Sin(seconds*2.6);
                // A small, rising sleep bubble fades at the end of each breath.
                double t=(seconds-started)%1.55/1.55;
                float r=(float)(2+4*t);
                float x=(float)(side*.21-9*t),y=(float)(side*.49-24*t);
                using(var pen=new Pen(Color.FromArgb((int)(205*Math.Sin(t*Math.PI)),65,164,173),1.6f))
                    canvas.DrawEllipse(pen,x-r,y-r,2*r,2*r);
            }
            if(pose==11) tilt=2.2*Math.Sin((seconds-started)*5);
            float size=side-15;
            canvas.TranslateTransform(side/2f+(float)offset,side-5-(float)hop);
            canvas.RotateTransform((float)tilt);
            int frame=pose>=0 ? pose+3 : hello ? 2 : blink ? 1 : 0;
            canvas.DrawImage(frames[frame],-size/2,-size,size,size);
            canvas.Restore(state);
        }

        public void Dispose() { foreach(var frame in frames) frame.Dispose(); }
    }
}
