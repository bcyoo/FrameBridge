#include "Adapter.h"
#include <vcclr.h>
using namespace System;
using namespace System::Threading;

namespace FrameCli {
    // Only this wrapper owns state. Native code never retains the pinned array.
    public ref class RegionCounter sealed {
        void* state;
        Object^ gate;

        void Close() {
            if (state != nullptr) {
                discard_history(state);
                state=nullptr;
            }
        }
    public:
        RegionCounter(int width, int height) : state(nullptr), gate(gcnew Object()) {
            state=allocate_history(width,height);
            if (!state) throw gcnew ArgumentOutOfRangeException("dimensions");
        }
        ~RegionCounter() {
            Monitor::Enter(gate);
            try { Close(); }
            finally { Monitor::Exit(gate); }
        }
        !RegionCounter() { Close(); }

        int Scan(array<Byte>^ bgra, int rowBytes) {
            if (bgra == nullptr || bgra->Length == 0) throw gcnew ArgumentException("bgra");
            Monitor::Enter(gate);
            try {
                if (!state) throw gcnew ObjectDisposedException("RegionCounter");
                pin_ptr<Byte> pixels=&bgra[0];
                const int n=count_regions(state,pixels,bgra->Length,rowBytes);
                if (n<0) throw gcnew ArgumentException("frame dimensions or stride");
                return n;
            }
            finally { Monitor::Exit(gate); }
        }
    };
}
