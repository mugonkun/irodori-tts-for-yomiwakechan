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
