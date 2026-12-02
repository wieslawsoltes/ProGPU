# Native MIL blur and drop shadow

The owned MIL channel reads original BlurEffect and DropShadowEffect packets and protects the typed animation handles through graph updates and deletion. It resolves the animated depth, color, direction, opacity and radius in the original order at scene preparation. The effect revision uses the channel's existing ordered resource walk.

The built-in visual filter keeps the original orthogonal-frame admission and scaled-radius quantization. Gaussian and box blur use their respective native kernel parameters. Drop shadow applies the original normalized basis to the directional offset and carries straight color with resolved alpha. A zero-radius blur retains only the original output clip or source-composite layer when those operations are present.

The retained filter samples the untruncated source, with local opacity and its owned spatial mask composed before the filter. The actual live rectangular and geometry clips attach to the final layer composite. Eligible source hit owners retain identity effect mapping over the original geometry. Explicit visual bounds expand only by the original blur radius and directional shadow support.

| Original source | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Mil/progpu_native_mil.cpp` | `904db81b61d4cd3e9618d6377c4aa3ad593ecfab07e978df5efe0f41f09e6460` |
| `src/ProGPU.Native/include/progpu_native_mil_commands.generated.hpp` | `46a6ba44a09ee046d78c724df24e8d6553da2c308837de7a4f983f96a72b25d0` |

Native and browser layer output, source application pixels and performance still require validation after the implementation phase.
