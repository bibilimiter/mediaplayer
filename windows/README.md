# MediaPlayer Windows版

Windows 専用の動画プレイヤー（C# / WPF / .NET 10 ＋ libvlc）。ブラウザ版（1つ上のフォルダ）とは別のアプリで、互いに影響しない。
使い方は [dist/使い方.txt](dist/使い方.txt)。

## 組み立て

    dotnet publish -c Release -o out/MediaPlayerWin

`out/MediaPlayerWin` をフォルダごと配る。Linux で組み立てるときは、Microsoft 配布の SDK を使う（Ubuntu の SDK には WPF の部品がない）。

- `VideoLAN.LibVLC.Windows.GPL` だけを参照する。付かない方も書くと、DVD とテレビ字幕の部品が入らない。
- libvlc は exe に入れない（`plugins` フォルダを横に置く必要がある）。
- `EnableCompressionInSingleFile` は切らない。切ると Wine で起動しなかった（本物の Windows では未確認）。

## 試すときの環境変数

- `MPW_DATA`：記録の置き場所　- `MPW_SW=1`：グラフィックボードを使わない　- `MPW_LOG=1`：くわしい記録

ライセンスは GPL-2.0-or-later（libvlc の GPL 版を使うため）。
