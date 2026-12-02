"""Compile inside a relocated native installation without allocating model VRAM.

Set PYTHONPATH to its server directory and run from the managed cache directory.
"""
from pathlib import Path
from triton import compile, jit
import triton.language as tl
from triton.compiler import ASTSource
from triton.runtime import driver

@jit
def copy_tile(input, output):
    indices = tl.program_id(0) * 32 + tl.arange(0, 32)
    tl.store(output + indices, tl.load(input + indices))

target = driver.active.get_current_target()
kernel = compile(ASTSource(copy_tile, {"input": "*fp32", "output": "*fp32"}), target=target)
assert bytes(kernel.asm["cubin"])[:4] == b"\x7fELF"
assert any(Path("triton").rglob("copy_tile.cubin"))
print("PASS relocated CUDA driver and Triton cubin compilation", target.arch)
