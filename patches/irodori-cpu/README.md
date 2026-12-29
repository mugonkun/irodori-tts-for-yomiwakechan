# patches/irodori-cpu/ — irodori-cpu の Windows 用の差分と検査

`build/build-irodori-cpu.ps1` だけが使う。元＝nyosegawa/irodori-cpu v0.2.1（471bd7b・Apache-2.0・公式は Windows 非対応）。
上の階の `patches/*.patch`（上流の Python に当てる物）とは別で、`build/assemble-app.ps1` はここを見ない。

| 檔 | 中身 |
|---|---|
| `0001-windows-build.patch` | Windows への移植と組み立て（`worker`・`say`・`options`・`voice`・`--version`。`serve`・`pull`・`update` は断る） |
| `0002-worker-add-voice.patch` | worker に `add_voice` を足す（`0001` の後に当てる） |
| `isa-audit-win.py` | 出来た exe の中に、CPU が持たないかもしれない命令が紛れていないことを確かめる。規則は檔の頭 |
| `smoke-win.py` | 出来た exe を実際に動かす検査。別の PC でも使う（下の「別の PC で確かめる」） |
| `test_build_tools.py` | 検査と台本そのもののテスト（`.venv-dev\Scripts\python.exe -m pytest patches\irodori-cpu -p no:cacheprovider -q`）。`tests/` の外なので、契約テストの一括では走らない |

## 組み立て

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\build-irodori-cpu.ps1
```

出力＝`build/out/cpu-fast/` の `irodori-cpu.exe`・`irodori-cpu.exe.sha256`・`build-info.json`・
`irodori-cpu.unstripped.exe`。**同じ入力なら、どのフォルダで組んでも 1 バイトも違わない**（2026-12-29 に 3 か所で確認）。
どれか 1 つでも検査に落ちたら終了コード 1 で、前の exe は置き換えない。

台本は、元のソース・コンパイラの版に加えて、**exe の中に入る llvm-mingw の部品 12 個の sha256** と、**出来上がりの sha256**
（`$ExpectedExeSha256`）も固定している。差分か道具を変えたときの手順：

1. 差分を変えたら `$BuildTag` を上げる。
2. 台本を走らせる。ほかの検査が全部通ったあと「this is not the reviewed exe」で止まり、新しい sha256 が出る。
3. 変わった訳を確かめてから、その値を `$ExpectedExeSha256` に書き、もう一度走らせる。

## 命令セットの事故と手当て

命令セット別の檔も `std::vector<float>::assign` のような共用の関数の写しを持っていて、リンカは**最初に出会った 1 つ**を
プログラム全体で使う。AVX-512 の檔の写しが残ると、AVX-512 の無い CPU はどの kernel を選んでも不正な命令で落ちる。
手当て＝**どの CPU でも動く部品を先、命令セット別の部品を後**に、部品のまま順に並べてリンクする（`CMakeLists.txt` の
`IN_ORDER`）。アーカイブ（`.a`）にすると順が読めなくなり、CMake は実行ファイル自身の檔を最後に回すので、それも部品にしてある。

検査は 2 段：
1. **静的**＝リンクの map と逆アセンブルで、全部の命令を「どの檔から来たか」に結びつけて見る。命令セット別の檔には、
   見直し済みの命令の一覧（`MNEMONICS`）に在る物しか許さない＝`dispatch.cpp` が CPU に尋ねていない拡張（VBMI など）の命令が
   入った版は、ここで落ちる。順を逆にして組むと
   38 件の違反が出て、その中に `vector<float>::assign`（上流が Linux で踏んだ物そのもの）が在る＝検査は効いている。
2. **動的**＝AVX-512 の部品（または基準を超える部品の全部）を INT3 で塗り潰した写しを作り、`IRODORI_KERNELS=avx2`・
   `avx-vnni`・`plain` で喋らせる。1 バイトでも踏めば落ちる。

**残る穴**＝CPU の見分け（`dispatch.cpp`）そのものは、AVX-512 の無い実機でしか確かめられない。次の手順で確かめる
（**2026-12-29 の時点で、まだどの実機でもやっていない**）。

## 別の PC で確かめる（AVX-512 の無い CPU）

見たいのは 2 つ＝**自動の見分けがその CPU に合う kernel を選ぶこと**と、**その CPU で最後まで喋ること**。
12900K（AVX-VNNI あり）と、AVX2 だけの PC（Ryzen 5000 まで・Intel 第 4〜10 世代の多く）の両方でやると、穴が塞がる。
相手の PC には何も入れない。フォルダ 1 つを置いて、終わったら消すだけ。

### 1. 渡す物を作る（組んだ PC・リポの直下で・Windows PowerShell）

`build\build-irodori-cpu.ps1` を通した後にやる。モデルは大きいので入れない。

```powershell
$kit = 'build\out\cpu-fast-work\ywk-cpu-check'
New-Item -ItemType Directory -Force "$kit\python" | Out-Null
Copy-Item build\out\cpu-fast\irodori-cpu.exe, build\out\cpu-fast\build\kernels-check.exe, build\out\cpu-fast\build\irodori-cpu.without-avx512.exe, build\out\cpu-fast\build\irodori-cpu.without-isa.exe, patches\irodori-cpu\smoke-win.py $kit
Copy-Item build\out\runtime-cpu-fast\* "$kit\python" -Exclude site-packages
Set-Content "$kit\python\python312._pth" "python312.zip`r`n." -Encoding Ascii
Copy-Item (Get-ChildItem build\out\app\voices\presets\*.wav)[0].FullName "$kit\ref.wav"
Compress-Archive "$kit\*" "$kit.zip" -Force
```

出来た `ywk-cpu-check.zip`（約 16 MB）を渡す。`python312._pth` を書き直すのは、元の檔に組んだ PC のパスが入っているから。

### 2. 相手の PC で動かす

1. zip を右クリック →「プロパティ」→「許可する」（出ていれば）→ `C:\ywk-cpu-check` に展開する。空きは 4 GB あればよい。
2. PowerShell を開いて、下を順に貼る（管理者でなくてよい）。モデルは 1.76 GB のダウンロード。
   「CPU（高速）」の声のデータがその PC に在れば、`curl.exe` の代わりにその `.gguf` を `model.gguf` の名で写してもよい。

```powershell
cd C:\ywk-cpu-check
curl.exe -L -o model.gguf https://huggingface.co/sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF/resolve/555e378bc9b97d75ea17888bfc2c03dcd256d479/Irodori-TTS-1.3B-PDD-4step-v5-Q8_0.gguf
(Get-CimInstance Win32_Processor).Name
(Get-FileHash model.gguf).Hash
(Get-FileHash irodori-cpu.exe).Hash
.\python\python.exe -I -B smoke-win.py --exe irodori-cpu.exe --kernels-check kernels-check.exe --work work --poisoned-avx512 irodori-cpu.without-avx512.exe --poisoned-isa irodori-cpu.without-isa.exe --model model.gguf --wav ref.wav --json result.json
"exit $LASTEXITCODE"
```

数分かかる。**画面に出た文を全部**と `result.json` を送り返してもらう。

### 3. 読み方

先に 2 つの値を見る：モデル＝`33B87BEC3B9BCC7D777B7ECDAEBD2B987584883098E119949F9AAF40CB3AD25D`、
`irodori-cpu.exe`＝台本の `$ExpectedExeSha256`（違えば、別の exe を試している）。

| 見る行 | 12900K | AVX2 だけの PC |
|---|---|---|
| `ok  worker: … kernels: ` の次の語（**自動の見分けの答え**） | `avx-vnni (` | `avx2 (` |
| `the poison ends a run with the avx512 kernels` | `SKIPPED` | `SKIPPED` |
| `avx-vnni kernels`・`no AVX-512 code runs with the avx-vnni kernels` | `ok` | `SKIPPED` |
| `avx2 kernels`・`only baseline code runs with the plain kernels` | `ok` | `ok` |
| 最後の 2 行 | `15 checks, 0 failed, 1 skipped`・`exit 0` | `15 checks, 0 failed, 3 skipped`・`exit 0` |

- **証拠になるのは、`worker` の行が `ok` で、その kernel の名が表のとおりで、`the poison ends …` が `SKIPPED` の 3 つが揃ったとき**。
  `worker` の検査は `IRODORI_KERNELS` を外して動かすので、選んだのは exe 自身である。`SKIPPED` は「この CPU に AVX-512 が無い」の意味で、
  これが `ok` なら AVX-512 の在る CPU（初期の BIOS の 12900K にも在る）なので、この確かめにはならない。
- `the worker ended with 0xc000001d`（不正な命令）が 1 つでも出たら、見分けか組み方の事故＝**配ってはいけない**。
- 何も出ずに exe が止められたら、Windows の保護（スマート アプリ コントロールなど）の可能性が高い。出た窓の文を写して送ってもらう。
  保護を切ってもらう必要は無い（別の PC で試す）。
- この手順は、組んだ PC（Ryzen AI Max+ 395・AVX-512 あり）で通して動くことを確かめてある（`avx512 (`・15 checks・0 failed・0 skipped）。

終わったら `C:\ywk-cpu-check` を消す。ほかの場所には何も書かない。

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
