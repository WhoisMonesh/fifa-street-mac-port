// Workarounds for guest startup/synchronization races in default.xex on Apple Silicon (ARM64).
//
// In sub_820509A8, FIFA Street spawns a worker thread (sub_82050728 -> sub_82050570 ->
// sub_82050928) before creating and storing the synchronization event pointers at obj+76
// and obj+80. Under macOS pthread scheduling + weak ARM64 memory ordering, the child
// thread frequently reaches sub_82050928 while *(obj + 80) is still 0, triggering an
// endless guest access violation loop at 0x00000004 and leaving the window black.

#include <atomic>
#include <chrono>
#include <cstdint>
#include <thread>

#include <rex/hook.h>

REX_EXTERN(__imp__sub_82050928);
REX_EXTERN(__imp__sub_82050968);

namespace {

inline bool WorkerEventsReady(const uint8_t* base, uint32_t obj) {
  // Valid guest RAM is 0x00010000..0x7EFFFFFF and 0x80000000..0xDFFFFFFF (0x7F000000..0x7FFFFFFF is MMIO).
  const bool is_mmio = (obj >= 0x7F000000u && obj < 0x80000000u);
  if (obj < 0x10000u || is_mmio || obj >= 0xDF000000u || (obj & 3u) != 0u) {
    return true;
  }
  std::atomic_thread_fence(std::memory_order_acquire);
  const auto* p76 = reinterpret_cast<const volatile uint32_t*>(base + obj + 76);
  const auto* p80 = reinterpret_cast<const volatile uint32_t*>(base + obj + 80);
  return (*p76 != 0u) && (*p80 != 0u);
}

inline void WaitForWorkerEvents(const uint8_t* base, uint32_t obj) {
  if (WorkerEventsReady(base, obj)) {
    return;
  }
  const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(5);
  for (int spin = 0; std::chrono::steady_clock::now() < deadline; ++spin) {
    if (spin < 100) {
      std::this_thread::yield();
    } else {
      std::this_thread::sleep_for(std::chrono::microseconds(50));
    }
    if (WorkerEventsReady(base, obj)) {
      return;
    }
  }
  REXKRNL_WARN("Worker event wait timed out for obj={:#x}", obj);
}

}  // namespace

REX_HOOK_RAW(sub_82050928) {
  WaitForWorkerEvents(base, ctx.r3.u32);
  __imp__sub_82050928(ctx, base);
}

REX_HOOK_RAW(sub_82050968) {
  WaitForWorkerEvents(base, ctx.r3.u32);
  __imp__sub_82050968(ctx, base);
}
