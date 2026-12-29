# irodori-cpu からの変更

`irodori-cpu.exe` は、[nyosegawa/irodori-cpu](https://github.com/nyosegawa/irodori-cpu) v0.2.1（471bd7b・
Copyright 2026 Sakasegawa・Apache License 2.0＝隣の `LICENSE`）を、irodori-tts-for-yomiwakechan のために
**変更して** Windows 用に組んだ物です。元の作者が配っている物ではなく、不具合の問い合わせ先も元の作者ではありません。
`irodori-cpu.exe --version` は、変更した印として `0.2.1+ywk.1` のように答えます。元のソースに NOTICE はありません。

| ファイル | 変更 |
|---|---|
| `CMakeLists.txt` | Windows の組み立てを追加（使わない部品を外す・命令セット別の部品をつなぐ順を決める） |
| `src/gguf.cpp` | モデルのファイルを Windows の API で読む |
| `src/cores.cpp` | CPU のコア数を Windows でも数える |
| `src/pages.cpp` | Windows に無いヘッダを外す |
| `tools/main.cpp` | 標準入出力をバイナリにする・異常終了の窓を出さない・`serve`／`pull`／`update` を外す |
| `tools/models.cpp` | Windows ではモデルを取りに行かない |
| `tools/worker.cpp` | 動いている間に声を足す `add_voice` を追加 |
| `tools/win-stubs.cpp`・`tools/irodori-cpu.rc`・`tools/irodori-cpu.manifest` | 新しいファイル（HTTP サーバーの代わり・版の情報・文字コードを UTF-8 にする指定） |

音声の合成の計算は変えていません。変更の全文は、このアプリのリポジトリの `patches/irodori-cpu/` にあります。

組み立てに使った llvm-mingw の実行時の部品（libc++・libunwind・compiler-rt・mingw-w64）が exe の中に入っています。
その許諾文は `../llvm-mingw/` にあります。

## Unicode のデータ

元のソースの `src/unicode-data.inc`（変更していません）は、Unicode 15.0.0 のデータから作られた表で、exe の中に入っています。
元のソースに、このデータの許諾文は付いていません。次の文は、Microsoft が .NET 9.0.19 の `THIRD-PARTY-NOTICES.TXT`
（NuGet の `microsoft.netcore.app.ref`）の「License notice for Unicode data」に載せている写しを、そのまま引いた物です。

```
Copyright © 1991-2022 Unicode, Inc. All rights reserved.
Distributed under the Terms of Use in https://www.unicode.org/copyright.html.

Permission is hereby granted, free of charge, to any person obtaining
a copy of the Unicode data files and any associated documentation
(the "Data Files") or Unicode software and any associated documentation
(the "Software") to deal in the Data Files or Software
without restriction, including without limitation the rights to use,
copy, modify, merge, publish, distribute, and/or sell copies of
the Data Files or Software, and to permit persons to whom the Data Files
or Software are furnished to do so, provided that either
(a) this copyright and permission notice appear with all copies
of the Data Files or Software, or
(b) this copyright and permission notice appear in associated
Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF
ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT OF THIRD PARTY RIGHTS.
IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS
NOTICE BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL
DAMAGES, OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE,
DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER
TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR
PERFORMANCE OF THE DATA FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder
shall not be used in advertising or otherwise to promote the sale,
use or other dealings in these Data Files or Software without prior
written authorization of the copyright holder.
```
