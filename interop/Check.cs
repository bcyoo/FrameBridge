using System;
using FrameCli;
using System.Threading.Tasks;

var image = new byte[520 * 80];
using var handle = new RegionCounter(128,80);
if (handle.Scan(image,520)!=1) throw new Exception("key frame");
image[512]=1;
if (handle.Scan(image,520)!=0) throw new Exception("padding");
image[16]=255;
if (handle.Scan(image,520)!=1) throw new Exception("patch");
Parallel.For(0,100,i=>
{
    try
    {
        if (i==45) handle.Dispose();
        else if(handle.Scan(image,520)!=0) throw new Exception("unchanged");
    }
    catch(ObjectDisposedException) { }
});
try { handle.Scan(image,520); throw new Exception("disposed"); }
catch (ObjectDisposedException) { Console.WriteLine("PASS  C++/CLI pinning, padding and overlapping disposal"); }
