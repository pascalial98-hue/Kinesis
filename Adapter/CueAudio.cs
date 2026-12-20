using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
namespace Kinesis;

// This engine owns one local source voice. It has no handle to game audio,
// no category controls, no system volume calls and no persistent loop buffer.
internal sealed unsafe class CueAudio:IDisposable
{
    private IXAudio2* engine;
    private IXAudio2MasteringVoice* output;
    private IXAudio2SourceVoice* source;
    private GCHandle storage;
    private float gain=-1;
    internal CueAudio()
    {
        IXAudio2* a=null;
        Marshal.ThrowExceptionForHR(DirectX.XAudio2Create(&a));
        engine=a;
        IXAudio2MasteringVoice* b=null;
        try
        {
            Marshal.ThrowExceptionForHR(engine->CreateMasteringVoice(&b));
            output=b;
        }
        catch { Dispose();throw; }
    }
    internal void Play(AudioCue cue,int offset,float volume)
    {
        Stop();
        if(volume<=0 || offset<0 || offset%2!=0 || offset>=cue.Pcm.Length)return;
        WAVEFORMATEX fmt=new(){wFormatTag=1,nChannels=1,nSamplesPerSec=48000,
                            nAvgBytesPerSec=96000,nBlockAlign=2,wBitsPerSample=16};
        IXAudio2SourceVoice* v=null;
        Marshal.ThrowExceptionForHR(engine->CreateSourceVoice(&v,&fmt));
        source=v;
        try
        {
            storage=GCHandle.Alloc(cue.Pcm,GCHandleType.Pinned);
            XAUDIO2_BUFFER buffer=new(){Flags=64,AudioBytes=(uint)(cue.Pcm.Length-offset),
                pAudioData=(byte*)storage.AddrOfPinnedObject()+offset};
            Gain(volume);
            Marshal.ThrowExceptionForHR(source->SubmitSourceBuffer(&buffer));
            Marshal.ThrowExceptionForHR(source->Start());
        }
        catch {Stop();throw;}
    }
    internal void Gain(float volume)
    {
        if(source==null || gain==volume)return;
        gain=float.IsFinite(volume)?Math.Clamp(volume,0,1):0;
        Marshal.ThrowExceptionForHR(source->SetVolume(gain));
    }
    internal void Stop()
    {
        if(source!=null)
        {
            source->Stop();source->DestroyVoice();source=null;
        }
        if(storage.IsAllocated)storage.Free();
        gain=-1;
    }
    public void Dispose()
    {
        Stop();
        if(output!=null){output->DestroyVoice();output=null;}
        if(engine!=null){engine->Release();engine=null;}
    }
}
