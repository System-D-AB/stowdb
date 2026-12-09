# Third-Party Notices

StowDB is Copyright 2026 System D AB and is licensed under the Apache License, Version 2.0 (see `LICENSE`).

The StowDB server and tools archives redistribute the third-party software listed below, under the terms of each
component's own licence.

> **A stated exception to this repository's rule.** StowDB's documents name no storage engine other than
> SystemD.Crystal. A licence notice must name what it licenses, so this file, and only this file, names the native
> storage library that SystemD.Crystal carries (spec 002, open question 3).

Where a licence text is identical for several components it is printed once, in the last section, and referred to
by name.

---

## 1. .NET runtime and ASP.NET Core

- **Project:** .NET (https://github.com/dotnet/runtime, https://github.com/dotnet/aspnetcore)
- **Copyright:** (c) .NET Foundation and Contributors. (c) Microsoft Corporation.
- **Licence:** MIT License
- **Carried as:** the self-contained runtime beside each executable (`System.*.dll`, `Microsoft.AspNetCore.*.dll`,
  `Microsoft.Extensions.*.dll`, the host and its native libraries). This includes the packages
  `Microsoft.Extensions.Hosting.WindowsServices`, `Microsoft.Extensions.Hosting.Systemd`,
  `System.ServiceProcess.ServiceController` and `Microsoft.AspNetCore.OpenApi`.
- The runtime itself carries third-party components; their notices are in the .NET repository's
  `THIRD-PARTY-NOTICES.TXT`.

## 2. Microsoft.OpenApi

- **Project:** OpenAPI.NET (https://github.com/microsoft/OpenAPI.NET)
- **Copyright:** (c) Microsoft Corporation.
- **Licence:** MIT License
- **Carried in:** the server archive (`Microsoft.OpenApi.dll`).

## 3. SystemD.Crystal

- **Project:** SystemD.Crystal (https://github.com/System-D-AB/crystal)
- **Copyright:** (c) SystemD.Crystal contributors.
- **Licence:** MIT License
- **Carried in:** both archives (`SystemD.Crystal.dll`). It is StowDB's storage kernel.

## 4. RocksDB (the native storage library inside SystemD.Crystal)

- **Project:** RocksDB (https://github.com/facebook/rocksdb)
- **Copyright:** (c) 2011-present, Facebook, Inc. (Meta Platforms, Inc.). Portions (c) 2011 The LevelDB Authors.
- **Licence:** dual-licensed under the GNU General Public License, version 2, and the Apache License, Version 2.0.
  StowDB redistributes it under the **Apache License, Version 2.0**. The LevelDB portions are under the BSD 3-Clause
  License.
- **Carried in:** both archives, as the native library (`rocksdb.dll` on Windows, `librocksdb.so` on Linux).

The native library is built with compression libraries linked into it:

| Component | Copyright | Licence |
|---|---|---|
| zlib (https://zlib.net) | (c) 1995-2026 Jean-loup Gailly and Mark Adler | zlib License |
| Zstandard (https://github.com/facebook/zstd) | (c) Meta Platforms, Inc. and affiliates | BSD 3-Clause License |
| LZ4 (https://github.com/lz4/lz4), where the build includes it | (c) 2011-2023 Yann Collet | BSD 2-Clause License |
| Snappy (https://github.com/google/snappy), where the build includes it | (c) 2011 Google Inc. | BSD 3-Clause License |

## 5. RocksDbSharp (the .NET binding of the native storage library)

- **Project:** rocksdb-sharp (https://github.com/curiosity-ai/rocksdb-sharp), NuGet package `RocksDB`
- **Copyright:** (c) 2016 Warren Falk. (c) 2023 Curiosity GmbH.
- **Licence:** BSD 2-Clause License
- **Carried in:** both archives (`RocksDbSharp.dll`).

## 6. ZstdSharp

- **Project:** ZstdSharp (https://github.com/oleg-st/ZstdSharp), NuGet package `ZstdSharp.Port`
- **Copyright:** (c) Oleg Stepanischev.
- **Licence:** MIT License
- **Carried in:** both archives (`ZstdSharp.dll`).

## 7. Serilog

- **Project:** Serilog (https://serilog.net), with `Serilog.Extensions.Hosting`, `Serilog.Extensions.Logging`,
  `Serilog.Sinks.File` and `Serilog.Sinks.Console` (https://github.com/serilog)
- **Copyright:** (c) Serilog Contributors.
- **Licence:** Apache License, Version 2.0
- **Carried in:** the server archive (`Serilog*.dll`). It writes the server's log files.

---

## Licence texts

### Apache License, Version 2.0

The full text is in `LICENSE`, beside this file: it is the licence StowDB itself is under. It is also at
http://www.apache.org/licenses/LICENSE-2.0.

### MIT License

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### BSD 2-Clause License

```
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### BSD 3-Clause License

```
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### zlib License

```
This software is provided 'as-is', without any express or implied
warranty.  In no event will the authors be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not
   claim that you wrote the original software. If you use this software
   in a product, an acknowledgment in the product documentation would be
   appreciated but is not required.
2. Altered source versions must be plainly marked as such, and must not be
   misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.
```
