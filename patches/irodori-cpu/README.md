# patches/irodori-cpu/ — irodori-cpu の Windows 用の差分と検査

`build/build-irodori-cpu.ps1` だけが使う。元＝nyosegawa/irodori-cpu v0.2.1（471bd7b・Apache-2.0・公式は Windows 非対応）。
上の階の `patches/*.patch`（上流の Python に当てる物）とは別で、`build/assemble-app.ps1` はここを見ない。

| 檔 | 中身 |
|---|---|
| `0001-windows-build.patch` | Windows への移植と組み立て（`worker`・`say`・`options`・`voice`・`--version`。`serve`・`pull`・`update` は断る） |
| `0002-worker-add-voice.patch` | worker に `add_voice` を足す（`0001` の後に当てる） |
| `isa-audit-win.py` | 出来た exe の中に、CPU が持たないかもしれない命令が紛れていないことを確かめる。規則は檔の頭 |
| `smoke-win.py` | 出来た exe を実際に動かす検査 |

## 組み立て

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\build-irodori-cpu.ps1
```

出力＝`build/out/cpu-fast/` の `irodori-cpu.exe`・`irodori-cpu.exe.sha256`・`build-info.json`・
`irodori-cpu.unstripped.exe`。**同じ入力なら、どのフォルダで組んでも 1 バイトも違わない**（2026-12-29 に 3 か所で確認）。
どれか 1 つでも検査に落ちたら終了コード 1 で、前の exe は置き換えない。差分を変えたら台本の `$BuildTag` を上げる。

## 命令セットの事故と手当て

命令セット別の檔も `std::vector<float>::assign` のような共用の関数の写しを持っていて、リンカは**最初に出会った 1 つ**を
プログラム全体で使う。AVX-512 の檔の写しが残ると、AVX-512 の無い CPU はどの kernel を選んでも不正な命令で落ちる。
手当て＝**どの CPU でも動く部品を先、命令セット別の部品を後**に、部品のまま順に並べてリンクする（`CMakeLists.txt` の
`IN_ORDER`）。アーカイブ（`.a`）にすると順が読めなくなり、CMake は実行ファイル自身の檔を最後に回すので、それも部品にしてある。

検査は 2 段：
1. **静的**＝リンクの map と逆アセンブルで、全部の命令を「どの檔から来たか」に結びつけて見る。順を逆にして組むと
   38 件の違反が出て、その中に `vector<float>::assign`（上流が Linux で踏んだ物そのもの）が在る＝検査は効いている。
2. **動的**＝AVX-512 の部品（または基準を超える部品の全部）を INT3 で塗り潰した写しを作り、`IRODORI_KERNELS=avx2`・
   `avx-vnni`・`plain` で喋らせる。1 バイトでも踏めば落ちる。

**残る穴**＝CPU の見分け（`dispatch.cpp`）そのものは、AVX-512 の無い実機でしか確かめられない。

## `add_voice`

`speech.cpp` の worker と同じ形。

```
→ {"type":"add_voice","id":"7","name":"v3","path":"C:\\…\\v3.voice.gguf"}
← {"type":"end","id":"7"}
← {"type":"error","id":"7","error":{"code":"invalid_argument","option":"path","message":"cannot open …"}}
```

- 足した声は次の `synthesize` から使える。同じ名なら置き換え。断られたときは何も変わらない。`info` の `voices` に出る。
- `path` は `irodori-cpu voice` が作った声ファイルだけ（wav は断る）。`name` に `none` は使えない。声を外す命令は無い。
- `--parallel 1`（既定）のときだけ。2 以上では `unsupported`（合成中の声を置き換えうるため）。
- この PC で 1 声 0.11 秒（4 スレッド・約 28 秒の参照音声）。
