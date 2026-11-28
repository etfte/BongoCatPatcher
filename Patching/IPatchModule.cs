using System;

namespace BongoCatPatcher;

public interface IPatchModule
{
    string Name { get; }
    bool IsEnabled(PatchOptions options);
    void Apply(PatchContext ctx, Action<string>? log);
}
