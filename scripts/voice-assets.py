"""Optional release tool. Runtime playback only uses bundled PCM, never source text."""
import asyncio
from pathlib import Path
import wave
import subprocess
import numpy as np
import edge_tts

root = Path(__file__).resolve().parents[1]
out = root / "native" / "voice"
out.mkdir(exist_ok=True)
lines = {
    "intro": ("嗨！我是小橘，你的桌面编程搭子！", 32),
    "semicolon": ("抓到啦！漏了个分号。", 32),
    "hello": ("嗨，小橘来啦！", 34),
    "here": ("我在呀，一起看看吧！", 31),
    "issue": ("咦，代码有个小问题，快来看看吧！", 31),
    "bracket": ("咦，括号好像没配对哦！", 30),
    "spelling": ("小橘发现，这里可能拼错啦！", 32),
    "mark": ("这个标点，好像用错啦！", 32),
    "compiler": ("编译报错啦，点我看看原因吧！", 29),
    "colon": ("这里好像少了一个冒号哦！", 30),
}
rate = 24000

def save(name, samples):
    data = np.clip(samples * 32767, -32767, 32767).astype("<i2")
    with wave.open(str(out / (name + ".wav")), "wb") as w:
        w.setparams((1, 2, rate, 0, "NONE", "NONE"))
        w.writeframes(data.tobytes())

async def main():
    limit = asyncio.Semaphore(3)
    async def render(name, text, pitch):
        if (out / (name+".wav")).exists(): return
        async with limit:
            for n in range(3):
                try:
                    req = edge_tts.Communicate(text,"zh-CN-XiaoyiNeural",rate="+12%",pitch=f"+{pitch}Hz")
                    audio = b"".join([b["data"] async for b in req.stream() if b["type"]=="audio"])
                    x = np.frombuffer(subprocess.check_output(["ffmpeg","-v","error","-i","pipe:0","-af",
                        "highpass=f=100,equalizer=f=3000:width_type=o:width=1.6:g=1.2,lowpass=f=10500",
                        "-ar",str(rate),"-ac","1","-f","f32le","pipe:1"],input=audio),dtype="<f4")
                    nz = np.nonzero(abs(x)>.004)[0]
                    x = x[max(0,nz[0]-1200):nz[-1]+2400]
                    y = .78*np.tanh(x*.18/np.sqrt(np.mean(x[abs(x)>.014]**2)))
                    y[:300]*=np.linspace(0,1,300)
                    y[-500:]*=np.linspace(1,0,500)
                    save(name,y)
                    return
                except Exception:
                    if n==2: raise
                    await asyncio.sleep(1)
    await asyncio.gather(*(render(k,*v) for k,v in lines.items()))

asyncio.run(main())
