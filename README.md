# BlobDesk

Windows x64 用のファイル受け渡しツールです。配布 ZIP を展開し、同梱の `BlobDesk.exe` を起動します。Azure Public Cloud のプライベートな Blob コンテナーに、利用者本人の Microsoft Entra ID で接続します。アプリ登録、共有 SAS、ストレージアカウントキーの用意は不要です。[最新版のダウンロード](https://github.com/noreeeeet/BlobDesk/releases/latest)

## 初回の準備

1. 管理者が、階層型名前空間が無効なストレージアカウントに、受け渡し用の非公開コンテナーを用意します。各ユーザーまたは利用者グループに、そのコンテナーのスコープで **ストレージ BLOB データ共同作成者** を割り当てます。端末から Blob の HTTPS エンドポイントと Entra の認証先への通信が必要です。[Blob のデータアクセスとロール](https://learn.microsoft.com/en-us/azure/storage/blobs/authorize-data-operations-cli)
2. 更新前・削除前のデータを 90 日保管する場合は、運用開始前に下記の「90 日の履歴保持」を設定します。本人確認に使う Azure の監査記録は「誰が操作したかの確認」の手順で有効にします。
3. 各端末に .NET Framework 4.8 と Windows MSI 版の Azure CLI を用意します。CLI は標準インストール先に対応しています。インストールには `winget install --exact --id Microsoft.AzureCLI` も使えます。[Azure CLI の配布元](https://learn.microsoft.com/en-us/cli/azure/install-azure-cli-windows)
4. `BlobDesk.exe` を起動し、コンテナー URL とテナント ID を入力します。URL の例は `https://examplestorage.blob.core.windows.net/exchange` です。「ユーザーを選んでサインインする」にチェックして、自分の業務アカウントを選択します。Azure CLI にすでにサインインしている場合はチェックを外して接続できます。
5. 接続後は画面上部にユーザーとコンテナーが表示されます。接続に成功した URL とテナント ID を Windows ユーザーごとに保存し、次回の起動時に再接続します。トークンの取得と更新には Azure CLI のサインイン状態を利用します。BlobDesk の設定ファイルには認証情報を保存しません。

## ファイル操作

上部リボンのアイコンにポインターを合わせると、操作の説明が表示されます。一覧では右クリックした項目に応じてメニューが変わります。フォルダーの「このフォルダーに貼り付け」はそのフォルダー内へ、余白の「貼り付け」は現在表示している場所へコピーまたは移動します。

| 操作 | 方法 |
| --- | --- |
| 持ち込み | エクスプローラーから一覧にドロップ、Ctrl+V、または「持ち込み」。フォルダーをドロップすると中身と空のフォルダーも取り込みます。フォルダーの行にドロップすると、その中に入ります。 |
| 持ち出し | 選択して「持ち出し」から保存先を指定します。Ctrl+C でエクスプローラーに貼り付けることもできます。外へのドラッグには Alt を押したまま一覧からドラッグし、取得が終わるまでマウスボタンを保持します。 |
| 編集 | ファイルをダブルクリックします。Office 文書やテキストなどは関連付けアプリで開き、その他の形式は「プログラムから開く」を利用します。同じファイルパスへの保存を監視し、サイズと更新日時が安定した作業コピーをハッシュで比較して変更分をアップロードします。「名前を付けて保存」で別のファイルに保存した場合は、そのファイルを改めて持ち込みます。 |
| 編集の終了 | 外部アプリで保存して文書を閉じ、画面下部の「編集を終了」を押します。最終同期の成功を確認してロックを解放します。Office などは複数文書で同じプロセスを共有するため、文書を閉じたことの確定にはこの操作を使います。 |
| フォルダー内の整理 | ドラッグで移動、Ctrl+ドラッグでコピー。Ctrl+X → Ctrl+V で別フォルダーへ移動、Ctrl+C → Ctrl+V でコピーできます。同じフォルダーにコピーすると新しい名前を入力できます。F2 で名前変更、Delete で削除、F5 で更新、Backspace で親に戻ります。 |

持ち込み・持ち出し・コピーは既存の同名ファイルを上書きしません。既存の Blob を更新するときは編集機能を使います。アプリで作った空フォルダーには 0 バイトの `.blobdesk-folder` を置きます。`.blobdesk/` は監査用の予約領域です。どちらも通常の一覧には表示されません。

## 誰が操作したかの確認

BlobDesk は Azure CLI が取得した Storage 向けのユーザートークンで各要求を認可します。アプリの操作ごとに UTC 時刻、テナント ID、ユーザーのオブジェクト ID、ユーザー名、端末名、対象と転送先、操作 ID、開始・完了・エラーを記録します。操作 ID は Blob 要求の `x-ms-client-request-id` にも付与します。

- **端末で確認する**場合は「操作ログ」を押します。`%LOCALAPPDATA%\BlobDesk\logs` の日別 JSONL を開けます。管理対象データの転送・変更は、開始記録を端末およびコンテナーに書いた後に実行します。
- **端末を横断して確認する**場合は、Azure Portal や Storage Explorer でコンテナー内の `.blobdesk/audit/yyyy/MM/dd/` を開きます。開始だけが残った操作は、中断や応答喪失によって結果が未確定の可能性があります。Azure 側の記録、対象の内容、端末の結果ログを照合してください。
- **本人の操作を Azure 側で確認する**場合は、ストレージアカウントの診断設定で **blob サービス**を選び、`StorageRead`、`StorageWrite`、`StorageDelete` を管理者用 Log Analytics ワークスペースへ送信します。リソース固有テーブルを選び、ワークスペースの閲覧・変更権限とログ保持期間を別途設定します。コンテナー内の JSON はデータ共同作成者が変更できるため、監査の根拠にはサービス側の `RequesterTenantId` と `RequesterObjectId` を使用します。[診断設定の説明](https://learn.microsoft.com/en-us/azure/storage/blobs/monitor-blob-storage)・[StorageBlobLogs の項目](https://learn.microsoft.com/en-us/azure/azure-monitor/reference/tables/storagebloblogs)

次の KQL で、アプリのログに記録された操作 ID に対応する要求を確認できます。

```kusto
StorageBlobLogs
| where TimeGenerated > ago(7d)
| where ClientRequestId == "<操作ログの operationId>"
| project TimeGenerated, OperationName, StatusCode, RequesterUpn,
          RequesterTenantId, RequesterObjectId, ObjectKey, ClientRequestId
| order by TimeGenerated asc
```

共有 Windows アカウントで同じ Azure CLI セッションを使い回すと、記録されるのはそのセッションの Entra ユーザーです。利用者ごとに Windows にログオンし、画面上部のサインイン名を確認してください。持ち出しログが示すのは端末への取得までです。取得後のローカルファイルの複製や転送は管理対象外です。

## 90 日の履歴保持

Azure Portal の対象ストレージアカウントで **データ保護 → BLOB の論理的な削除を有効にする** を選び、保持期間を **90 日** にします。ここで想定する構成は **階層型名前空間が無効、Blob バージョン管理も無効** のブロック Blob です。この構成では上書き前のデータは論理削除されたスナップショットに、削除データは論理削除された Blob になります。通常の一覧には現れず、保持期間を過ぎると Azure が削除します。保持中はストレージ料金が発生します。既存アカウントでバージョン管理が有効な場合、以前のバージョンの削除にはライフサイクル規則も必要です。ほかの用途と保持要件が違う場合は専用アカウントを使用してください。[Azure の論理削除と上書き時の挙動](https://learn.microsoft.com/en-us/azure/storage/blobs/soft-delete-blob-overview)

復元は Azure Portal または Storage Explorer で削除済み項目を表示して行います。削除済みファイルは「削除の取り消し」、上書き前の内容は削除を取り消して復元したスナップショットを現行 Blob にコピーします。これらの設定と復元はストレージ管理者が行います。BlobDesk はアカウントの保持ポリシーを変更・検証しません。[Blob の復元手順](https://learn.microsoft.com/en-us/azure/storage/blobs/soft-delete-blob-manage)

## ロック・障害時・転送の範囲

急いでロックを解除するには、**F5 で更新 →「ロック中」のファイルを右クリック →「強制ロック解除…」** を選び、対象名を確認します。操作はサインインユーザー名とともに監査ログに残ります。元の端末がまだ編集中なら、その端末の未送信分は作業コピーに残ります。自分の画面で編集中の文書には「編集を終了」または「作業コピーを残して解除」を使います。

- 編集開始時に元の Blob に 60 秒のリースを取り、通常は 12 秒ごとに更新します。編集中も他端末からの読み取りは可能です。書き込みにはリース ID と直前の ETag を使い、競合時はアップロードを止めます。異常終了時は Azure 側でリースが失効します。[Blob リースの仕様](https://learn.microsoft.com/en-us/rest/api/storageservices/lease-blob)
- 通信断やロック喪失時は、画面下部の同期状態を確認してください。「作業コピーを残して解除」で同期を終了できます。「作業フォルダー」内の `origin.json` に元のコンテナーと Blob 名、隣の `file` フォルダーに文書があります。最新版と照合し、必要な内容を新たな編集セッションへ反映できます。編集中の CLI 認証が切れた場合は、同じユーザーで `az login --tenant <テナントID>` を実行して再認証できます。
- フォルダー移動は対象 Blob を列挙し、Azure 上でコピー先をすべて作成してから、コピー先の ETag を確認してロックを取り、元を ETag 条件付きで削除します。フォルダー単位の一括トランザクションではありません。中断時は一部のコピーや移動元が残るので、一覧を更新して操作ログでファイルごとの結果を確認してください。コピー中に追加された別ファイルは元に残ります。[Azure 内コピーの仕様](https://learn.microsoft.com/en-us/rest/api/storageservices/put-blob-from-url)
- アップロードとコンテナー内コピーは 1 ファイル 5,000 MiB までです。編集保存はファイル単位で送信します。既存の手動スナップショットなどで Azure が削除を拒否した場合は、そのエラーを表示します。Windows の予約名やリンク先をたどる取り込みは対象外です。
- Ctrl+C と外向きドラッグは、エクスプローラーへ実ファイルを渡すため `%LOCALAPPDATA%\BlobDesk\exports` に作業用の持ち出しコピーを作ります。コピーを用意した時点で持ち出しを記録します。貼り付け・利用が済んだコピーは端末の運用に合わせて削除してください。Blob の 90 日保持は端末の作業コピーや操作ログには適用されません。

## ビルドと検証

リポジトリのルートから Windows PowerShell または PowerShell で実行します。

```powershell
.\BlobDesk\build.ps1
python .\BlobDesk\tests\test_protocol.py
```

テストはローカルの模擬 Blob エンドポイントを起動し、ページ送り、空フォルダー、双方向転送、2 クライアントの競合、保存・最終同期、移動失敗時の元データ保持、作業コピーの退避、監査の操作 ID を確認します。実環境の受入確認では、別々のユーザーで同じ検証用コンテナーを開き、一方の編集ロック・解除、Azure のログに出る各自の ID、上書き・削除したテスト文書の復元を確認してください。
