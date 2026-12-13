# Third-party notices

## HarpoS7

- Source: https://github.com/bonk-dev/HarpoS7, tag v1.2.0, commit `151b046053fd0f31c1ac06212fafc032f4ab25e0`
- License: MIT
- Location: `dotnet/src/OpenPEData/Online/ThirdParty/HarpoS7/`, compiled into `OpenPEData.dll`
- Use: authentication and password legitimation on connections without TLS
- Changes: namespaces renamed, types made internal, `CommunityToolkit.HighPerformance` replaced by
  `Utilities/Compatibility/MemoryOwner.cs`, no fixed fill sequence in debug builds, unused transport helpers not included

```
Copyright © 2024 bonk

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the “Software”), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED “AS IS”, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## BouncyCastle.Cryptography

- Source: https://github.com/bcgit/bc-csharp
- License: MIT
- Use: NuGet package reference (TLS); not part of this repository's sources
