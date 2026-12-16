# Bindings
[![dotnet-test](https://github.com/AndanteTribe/Bindings/actions/workflows/dotnet-test.yml/badge.svg)](https://github.com/AndanteTribe/Bindings/actions/workflows/dotnet-test.yml)
[![Releases](https://img.shields.io/github/release/AndanteTribe/Bindings.svg)](https://github.com/AndanteTribe/Bindings/releases)
[![openupm](https://img.shields.io/npm/v/jp.andantetribe.bindings?label=openupm&registry_uri=https://package.openupm.com)](https://openupm.com/packages/jp.andantetribe.bindings/)
[![GitHub license](https://img.shields.io/github/license/AndanteTribe/Bindings.svg)](./LICENSE)

[English](README.md) | 日本語

## 概要
**Bindings** は、uGUI をベースにした Unity 向け MVVM 自動 UI バインディングフレームワークです。

Roslyn ソースジェネレーターを利用し、アノテーションを付与した C# コードから ViewModel と View の partial クラスを自動生成することで、ボイラープレートを排除し、UI とデータモデルを常に同期させます。

再バインド要求は Canvas レンダリング直前（`Canvas.preWillRenderCanvases`）に一括実行されます。実行待ちの要求は View ごとに1回のバインドにまとめられ、`await publisher.PublishRebindMessageAsync<T>()` で結果を共有できます。最初の要求のキャンセルトークンはバインド自体に適用され、後続の要求では自分の待機だけをキャンセルできます。

## 要件
- Unity 6000.7 以上
- Unity uGUI 2.7.0 以上
- C# 14: 利用側の `.asmdef` と同じフォルダーに `-langversion:14` を記載した `csc.rsp` を配置してください。パッケージのサンプルにはこのファイルを同梱しています。無関係なパッケージにも影響する `Assets/csc.rsp` での全体指定は避けてください。

> [!IMPORTANT]
> Unity 6000.0 以上 6000.7 未満では、[Bindings 0.16.0](https://github.com/AndanteTribe/Bindings/blob/0.16.0/README_JA.md) を使用してください。Package Manager からインストールする場合は、下記の Git URL の末尾に `#0.16.0` を付けてください。

## インストール
`Window > Package Manager` から Package Manager ウィンドウを開き、`[+] > Add package from git URL` を選択して以下の URL を入力します。

```
https://github.com/AndanteTribe/Bindings.git?path=src/Bindings.Unity/Packages/jp.andantetribe.bindings
```

## クイックスタート

### 1. ViewModel を定義する

`partial` クラスに `[ViewModel]` を付与します。`[Required]` でコンストラクタ引数を宣言し、`[Schema]` で UI バインドを宣言します。

```csharp
using Bindings;

namespace MyApp
{
    [ViewModel]
    public partial class CounterViewModel
    {
        [Required]
        private readonly CounterModel _model;

        [Schema(PathResolver.TMPro.TMP_Text.text)]
        public partial int Count { get; set; }

        [Schema(PathResolver.UnityEngine.UI.Button.onClick)]
        private void Increment()
        {
            Count += 1;
        }

        [Schema(PathResolver.UnityEngine.UI.Button.onClick)]
        private void Decrement()
        {
            Count -= 1;
        }

        partial void OnPostBind()
        {
            _model.Count = Count;
        }
    }
}
```

ソースジェネレーターにより以下のファイルが自動生成されます。
- `MyApp.CounterViewModel.g.cs` — プロパティ、コンストラクタ、パブリッシャー配線を含む partial ViewModel クラス。
- `MyApp.CounterView.g.cs` — シリアライズされた UI コンポーネントフィールドとバインドロジックを含む sealed partial View クラス。

### 生成されるコード

**`MyApp.CounterViewModel.g.cs`**

```csharp
#nullable enable

namespace MyApp
{
    public partial class CounterViewModel : global::Bindings.IViewModel
    {
        private readonly global::Bindings.IMvvmPublisher _publisher;
        internal readonly global::UnityEngine.Events.UnityAction _incrementAction;
        internal readonly global::UnityEngine.Events.UnityAction _decrementAction;

        public partial int Count
        {
            get => field;
            set
            {
                field = value;
                PublishRebindMessage();
            }
        }

        public CounterViewModel(global::MyApp.CounterModel model, global::Bindings.IMvvmPublisher publisher)
        {
            _publisher = publisher;
            _model = model;
            this._incrementAction = this.@Increment;
            this._decrementAction = this.@Decrement;
            OnPostConstruct();
        }

        public void NotifyCompletedBind() => OnPostBind();

        partial void OnPostBind();

        partial void OnPostConstruct();

        private static readonly global::System.Action<global::System.Exception> s_logPublishException = LogPublishException;

        private void PublishRebindMessage()
        {
            var awaiter = _publisher.PublishRebindMessageAsync<global::MyApp.CounterViewModel>().GetAwaiter();
            if (awaiter.IsCompleted)
                global::Bindings.ValueTaskAwaiterExtensions.CompleteSynchronously(awaiter);
            else
                global::Bindings.ValueTaskAwaiterExtensions.UnsafeOnFaulted(awaiter, s_logPublishException);
        }

        private void Publish<T>(T message)
        {
            var awaiter = _publisher.PublishAsync<T>(message).GetAwaiter();
            if (awaiter.IsCompleted)
                global::Bindings.ValueTaskAwaiterExtensions.CompleteSynchronously(awaiter);
            else
                global::Bindings.ValueTaskAwaiterExtensions.UnsafeOnFaulted(awaiter, s_logPublishException);
        }

        private static void LogPublishException(global::System.Exception exception)
        {
            if (global::UnityEngine.Debug.isDebugBuild)
                global::UnityEngine.Debug.LogException(exception);
        }
    }
}
```

**`MyApp.CounterView.g.cs`**

```csharp
#nullable enable

namespace MyApp
{
    [global::System.Serializable]
    public sealed partial class CounterView : global::Bindings.IView<global::MyApp.CounterViewModel>
    {
        [global::System.NonSerialized]
        private global::MyApp.CounterViewModel _viewModel = null!;

        [global::UnityEngine.SerializeField]
        private global::TMPro.TMP_Text _countText = null!;

        [global::UnityEngine.SerializeField]
        private global::UnityEngine.UI.Button _incrementButton = null!;

        [global::UnityEngine.SerializeField]
        private global::UnityEngine.UI.Button _decrementButton = null!;

        private CounterView()
        {
        }

        void global::Bindings.IView<global::MyApp.CounterViewModel>.Initialize(
            global::MyApp.CounterViewModel viewModel)
        {
            _viewModel = viewModel;
        }

        global::System.Threading.Tasks.ValueTask global::Bindings.IView.BindAsync(
            global::System.Threading.CancellationToken _)
        {
            BindAll();
            return default;
        }

        private void BindAll()
        {
            global::Bindings.TextMeshProExtensions.SetValue(_countText, _viewModel.Count);
            _incrementButton.onClick.RemoveAllListeners();
            _incrementButton.onClick.AddListener(_viewModel._incrementAction);
            _decrementButton.onClick.RemoveAllListeners();
            _decrementButton.onClick.AddListener(_viewModel._decrementAction);
            OnPostBind();
            _viewModel.NotifyCompletedBind();
        }

        partial void OnPostBind();
    }

#if DEBUG || UNITY_ENABLE_CHECKS
    public sealed partial class CounterView : global::Bindings.IMvvmSubscriber<global::Bindings.DebugBindMessage>
    {
        void global::Bindings.IMvvmSubscriber<global::Bindings.DebugBindMessage>.OnReceivedMessage(
            global::Bindings.DebugBindMessage message)
        {
            message.BindTo(this);
            global::Bindings.TextMeshProExtensions.SetValue(_countText, _viewModel.Count);
            OnPostBind();
            _viewModel.NotifyCompletedBind();
        }
    }
#endif
}
```

### 2. シーンに Binder を設定する

1. シーン内の GameObject に `Binder` コンポーネントを追加します。
2. Inspector で、生成された `CounterView` インスタンスを **Views** リストに割り当てます。
3. `binder.Initialize(viewModel)` で ViewModel を関連付け、`await binder.RunAsync()` を実行する（または **Run On Start** を有効にする）と UI がバインドされます。引数に渡したキャンセルトークンは今回のバインドにのみ適用され、以降の再バインドには影響しません。

```csharp
public class GameEntry : MonoBehaviour
{
    [SerializeField] private Binder _binder;

    private async void Start()
    {
        var model = new CounterModel();
        var publisher = _binder; // Binder は IMvvmPublisher を実装しています
        var viewModel = new CounterViewModel(model, publisher);
        _binder.Initialize(viewModel);
        await _binder.RunAsync();
    }
}
```

#### Binder Inspector の使い方

`Binder` コンポーネントにはカスタム Unity Inspector が付属しており、コードを書かずに View を登録できます。

**手順 1 — View の追加：名前空間の選択**

**Add View** ボタンをクリックすると、ドロップダウンが表示されます。登録したい View が属する名前空間を選択します。

![Add View – 名前空間の選択](https://github.com/user-attachments/assets/a9c4f6a7-9c4e-44b9-af94-5e830600e57e)

**手順 2 — View の追加：View の選択**

名前空間を選択すると、その名前空間に含まれるすべての View 型の一覧が表示されます。追加したい View をクリックします。

![Add View – View の選択](https://github.com/user-attachments/assets/f79c5a2b-2cac-46b2-889f-0cd3cd05f283)

**手順 3 — UI コンポーネントの割り当て**

選択した View が **Views** リストに登録されます。View に宣言された各 `[SerializeField]` が Inspector にスロットとして表示されるので、対応する UI GameObject をそれぞれのスロットにドラッグして割り当てます。View を削除するには、エントリ右上の **−** ボタンをクリックします。

![UI コンポーネントの割り当て](https://github.com/user-attachments/assets/fff8c683-2c58-47b3-b964-29e040337fc9)

**手順 4 — Preview**

**Add View** ボタンの下にある **Preview** ボタンをクリックすると、登録されている各 View に紐づく ViewModel の編集可能な値が表示されます。Inspector から直接値を入力し、**Invoke** ボタンを押すとバインドが適用されるので、UI が想定通りに更新されるか検証できます。

表示対象は、Unity が描画できる型の public フィールド、public setter を持つプロパティ、または `[Required]` 付きのフィールド・プロパティです。**Invoke** を押すたびに View ごとに ViewModel を生成し、`[Required]` の値はコンストラクタに渡します。Binder を編集するとプレビューは閉じ、入力値は破棄されます。

![Preview と Invoke](https://github.com/user-attachments/assets/2d34fa59-19ec-4e8b-8c82-10608e63b287)

## 属性一覧

### `[ViewModel]`

`partial` クラスまたは構造体に付与し、ViewModel としてマークしてソース生成をトリガーします。

| パラメータ | 型 | デフォルト | 説明 |
|-----------|-----|-----------|------|
| `requireBindImplementation` | `bool` | `false` | `true` の場合、`BindAsync` の自動生成をスキップします。[バインドとシリアライズ](#バインドとシリアライズ)を参照してください。 |

### `[Required]`

フィールドまたはプロパティに付与し、生成されるコンストラクタの引数として追加します。各メンバーの型の引数を受け取り、代入します。Requiredメンバーは宣言順に並び、最後に `IMvvmPublisher publisher` が続きます。Requiredメンバーがなければ、引数は `publisher` のみです。

生成コンストラクタは内部の `IMvvmPublisher`、`[Required]` メンバーの順に代入します。Required と Schema を併用した setter からも安全に通知できます。ViewModel クラスでは、続けて `partial void OnPostConstruct();` を呼び出します。Publisher が必要な一度だけの初期化にはこのフックを実装してください。構造体にはこのフックを生成しません。

### `[Schema(bindingPath, id, format, tooltip)]`

public インスタンス partial プロパティ定義、またはメソッドに付与し、UI コンポーネントにバインドします。同一メンバに複数回付与できます。プロパティには public な getter とセミコロンのみのアクセサーが必要です。不正な定義には [BND008](docs/diagnostics/BND008.ja.md) を報告します。

| パラメータ | 型 | デフォルト | 説明 |
|-----------|-----|-----------|------|
| `bindingPath` | `string` | 必須 | バインド先の完全修飾コンポーネントメンバパスを、文字列または `PathResolver` 経由で指定します（例: `PathResolver.TMPro.TMP_Text.text`）。 |
| `id` | `int` | `-1` | **同じコンポーネント型かつ同じ非負ID** のエントリでViewフィールドを共有します。`-1` は各エントリが独立します。`-1` 未満は [BND002](docs/diagnostics/BND002.ja.md) を発生させます。 |
| `format` | `string` | `""` | `TMPro.TMP_Text.text` バインド時に適用する書式文字列（例: `"N0"`）。それ以外のバインディングパスでは無視されます。 |
| `tooltip` | `string` | `""` | 生成された View コンポーネントフィールドに表示する Unity Inspector のツールチップテキスト。 |

#### GameObject のアクティブ状態バインド

`bindingPath` に `UnityEngine.GameObject.activeSelf`（または `PathResolver.UnityEngine.GameObject.activeSelf`）を指定すると、生成される View は `GameObject.SetActive(bool)` でアクティブ状態を切り替えます。

例:

```csharp
[Schema(PathResolver.UnityEngine.GameObject.activeSelf)]
public partial bool IsVisible { get; set; }
```

生成されるバインディングでは `_isVisibleGameObject.SetActive(_viewModel.IsVisible);`（または相当する生成ヘルパー）が呼ばれ、アクティブ状態が反映されます。

#### RectTransform の計算後サイズバインド

現在のアンカーを維持しながら `RectTransform` の計算後サイズへ `Vector2` をバインドする場合は、`PathResolver.UnityEngine.RectTransform.rect.size` を指定します。

```csharp
[Schema(PathResolver.UnityEngine.RectTransform.rect.size)]
public partial Vector2 Size { get; set; }
```

生成される View は、水平軸へ `Size.x`、垂直軸へ `Size.y` を渡して `RectTransform.SetSizeWithCurrentAnchors` をそれぞれ1回呼び出します。この動作は明示的にこのパスを選んだ場合だけ有効であり、`PathResolver.UnityEngine.RectTransform.sizeDelta` は引き続き `RectTransform.sizeDelta` へ直接代入します。

## 生成コードの規則

### 型と命名

- ViewModelはpartialなクラスまたは構造体です。型名の末尾は `ViewModel`、またはその後にASCII数字（`0`～`9`）だけを付けた形式にします。この最後の `ViewModel` だけを `View` に置換し、数字は維持します。例：`CounterViewModel2` → `CounterView2`。[BND001](docs/diagnostics/BND001.ja.md)を参照してください。
- 生成Viewは `IView<T>` を実装するsealed partial classです。ViewModelと同じアクセシビリティと親型チェーンを維持します。親型もすべてpartialである必要があります。対応するアクセシビリティは [BND004](docs/diagnostics/BND004.ja.md) を参照してください。
- 生成ファイル名には名前空間と親型を含めます。例：`MyApp.Screen.CounterViewModel.g.cs`、`MyApp.Screen.CounterView.g.cs`。生成コードの型参照は、ユーザー定義名との衝突を避けるため完全修飾名を使用します。
- Schema プロパティ名は宣言どおりに維持します。Required のコンストラクター引数は、先頭の `_` をすべて除去し、続けて先頭の `m_` を1つ除去して先頭文字を小文字にします。結果は空でない有効な識別子である必要があります。

| Required メンバー名 | Required引数 |
| --- | --- |
| `_count`、`__count`、`m_count`、`_m_count`、`Count` | `count` |
| `m_Service` | `service` |
| `myService` | `myService` |

Schema 属性を複数付けても、プロパティごとに生成する partial 実装は1つです。`private set`・`init`・getter のみの定義を含め、アクセサーの宣言を維持します。getter は C# 14 の `field` でコンパイラー生成の backing field を読み、`set` / `init` は代入して再バインドを要求します。同じ値でも通知します。readonly struct では getter のみの定義を使用できます。

移行時は `[Schema] private int _count;` を `[Schema] public partial int Count { get; set; }` に変更し、ユーザーコードからも `Count` を使います。Bindings は ViewModel や backing field にシリアライズ属性を生成せず、Inspector のプレビューには独立したスロットを使用します。初期値は partial 定義側に記述できます。旧診断 BND007 と BND009 は削除しました。

### コンポーネントフィールドと共有

生成コンポーネントフィールド名は、正規化したメンバー名とコンポーネント名を組み合わせます。`TMP_Text` への `Count` のバインドは `_countText`、`Button` への `Increment` のバインドは `_incrementButton` です。メンバー名には上記の先頭小文字の正規化を使います。コンポーネントの接尾辞はクラス名の最後のアンダースコアより後ろ（`TMP_Text` → `Text`）を使い、空になる場合はクラス名全体を使います。

- 同じコンポーネント型かつ同じ明示的な `id >= 0` のエントリは、1つのフィールドを共有します。最初に収集したメンバー名を採用します。プロパティ、メソッドの順で、それぞれ宣言順に収集します。ID自体をフィールド名へ付加するわけではありません。
- ID省略または `id = -1` の各エントリは独立します。名前が異なれば連番はなく、同じ名前が競合した場合にだけ出現順に `1`、`2` などを付加します。使用済みの名前は飛ばします。
- `Submit` に同じButtonのSchemaを2つ付けると、`_submitButton1` と `_submitButton2` になります。別々の `Increment` と `Decrement` なら `_incrementButton` と `_decrementButton` です。
- `RectTransform.rect.size` と `RectTransform.sizeDelta` は、同じ明示的IDでRectTransformを共有できます。
- コンポーネントフィールドはシリアライズ対象です。Schemaプロパティ、Schemaメソッドの順に参照を処理し、初出順に宣言します。共有コンポーネントの宣言は1つです。
- tooltipを指定するとUnityの `Tooltip` 属性になります。最初の非空値を採用し、共有フィールドで異なる非空値が競合した場合は [BND003](docs/diagnostics/BND003.ja.md) になります。

### バインドとシリアライズ

最初にプロパティのSchema、次にメソッドのイベントSchemaを適用します。TMPテキストは `TextMeshProExtensions.SetValue`、`activeSelf` と `rect.size` は前述の専用APIを使い、それ以外のプロパティバインドは直接代入します。コンポーネントとイベントの組み合わせごとに `RemoveAllListeners()` を1回呼び、各メソッドを `AddListener` で登録します。最後にViewの `OnPostBind`、続けて `NotifyCompletedBind` 経由でViewModelの `OnPostBind` を呼びます。

`requireBindImplementation: true` の場合は、partial Viewに `IView.BindAsync` を実装し、準備できた時点で生成済みの `BindAll()` を呼んでください。既定の実装は `BindAll()` を同期実行し、完了済みの `ValueTask` を返します。

`DebugBindMessage` とそのサブスクライバーは `DEBUG || UNITY_ENABLE_CHECKS` の条件でコンパイルします。サブスクライバーはプロパティのバインドだけを適用して同じ完了フックを呼び、イベントリスナーの再登録は行いません。

Viewには、Binderの `[SerializeReference]` による保持のため、常に `[Serializable]` を付与します。ViewModelへの参照はシリアライズしません。

## `IMvvmSubscriber<T>` によるメッセージング

自動 UI 再バインドに加え、ViewModel は任意のメッセージを、オプトインした View に送信できます。これにより、ViewModel を View の具体的な型に依存させることなく、ダイアログ表示やアニメーション再生などのイベントをプッシュできます。

**仕組み:**

1. メッセージ型を定義します（通常は `readonly struct`）。
2. ViewModel に自動生成される `Publish` メソッドを `Publish(message)` のように呼び出します。
3. 受信する partial View に `IMvvmSubscriber<T>` を実装し、`OnReceivedMessage` でメッセージを処理します。

```csharp
// 1. メッセージを定義する
public readonly struct ShowDialogMessage
{
    public readonly string Text;
    public ShowDialogMessage(string text) => Text = text;
}

// 2. ViewModel からパブリッシュする
[ViewModel]
public partial class MyViewModel
{
    [Schema(PathResolver.UnityEngine.UI.Button.onClick)]
    private void OnConfirm()
    {
        Publish(new ShowDialogMessage("よろしいですか？"));
    }
}

// 3. View で受信する（生成コードと同じ partial クラスに記述）
public sealed partial class MyView : IMvvmSubscriber<ShowDialogMessage>
{
    void IMvvmSubscriber<ShowDialogMessage>.OnReceivedMessage(ShowDialogMessage message)
    {
        // message.Text を使ってダイアログを表示する
    }
}
```

`Binder` は、Views リスト内で該当の `IMvvmSubscriber<T>` または `IAsyncMvvmSubscriber<T>` を実装しているすべての View にメッセージを配信します。

非同期でメッセージを処理する場合は、`IAsyncMvvmSubscriber<T>` を実装し、`OnReceivedMessageAsync` で処理します。

ViewModel 側で配信完了を待つ場合は、`Publish(message)` の代わりに `await _publisher.PublishAsync(message, cancellationToken)` を使用します。

## アナライザー診断

誤った使い方を検出し、修正すべき箇所をコンパイル時に報告します。

各IDから、原因・例・対象外の条件・Code Fixの有無・ソース生成への影響を説明するページへ移動できます。IDEの診断ヘルプは、アナライザーDLLに記録されたビルド元コミットの英語ページを開き、各ページから日本語へ切り替えられます。

| ID | レベル | 条件 |
|----|--------|------|
| [`BND001`](docs/diagnostics/BND001.ja.md) | エラー | `[ViewModel]` を付与した型の名前の末尾が `ViewModel`、またはその後にASCII数字（`0`～`9`）だけを付けた形式ではない。 |
| [`BND002`](docs/diagnostics/BND002.ja.md) | エラー | `[Schema]` の `id` に `-1` 未満の値が指定された。 |
| [`BND003`](docs/diagnostics/BND003.ja.md) | エラー | 複数の `[Schema]` エントリが同一 View フィールドに対して異なるツールチップ値を指定した。 |
| [`BND004`](docs/diagnostics/BND004.ja.md) | エラー | `[ViewModel]` 型またはその親型のアクセシビリティを生成コードで表現できない。 |
| [`BND006`](docs/diagnostics/BND006.ja.md) | エラー | `IView` を実装するクラスが `MonoBehaviour` を継承している。View は通常の C# クラスとして実装する。 |
| [`BND008`](docs/diagnostics/BND008.ja.md) | エラー | Schema プロパティが public な getter を持つ対応可能な public インスタンス partial 定義ではない。 |

### ベストプラクティス診断

`BNDP` は Bindings の作者が推奨する設計・書き方を示す診断です。既定ではエラーです。プロジェクトの方針に合わせて重大度を変更してください。

| ID | レベル | 推奨事項 |
|----|--------|----------|
| [`BNDP002`](docs/diagnostics/BNDP002.ja.md) | エラー | View 内で ViewModel を直接生成せず、View の外で生成して受け渡す。 |
| [`BNDP003`](docs/diagnostics/BNDP003.ja.md) | エラー | 子 ViewModel を保持・公開するだけで自身の処理に使わない場合、その所有を親 ViewModel の外へ移す。 |
| [`BNDP004`](docs/diagnostics/BNDP004.ja.md) | エラー | 引数を自分自身の公開 Schema プロパティへそのまま代入するだけのメソッドを作らず、プロパティへ直接代入する。 |
| [`BNDP005`](docs/diagnostics/BNDP005.ja.md) | エラー | ViewModel が `UIBehaviour` またはその派生コンポーネント型を直接参照している。コンポーネントへのアクセスは View に配置する。 |
| [`BNDP006`](docs/diagnostics/BNDP006.ja.md) | エラー | ViewModel が `Bindings.Binder` を直接参照している。メッセージの発行には `IMvvmPublisher` を使用し、Binder は ViewModel の外で管理する。 |

### 重大度の設定

`.editorconfig`（推奨）またはコード分析ルールセットファイル（`.ruleset`）で、診断ごとに重大度を設定します。`.ruleset` はコンパイラに明示的に指定する必要があります。例えば `.editorconfig` で `BNDP002` を IDE の提案に留める場合は、次のように指定します。

```ini
[*.cs]
dotnet_diagnostic.BNDP002.severity = suggestion
```

無効にする場合は `none` を指定します。ベストプラクティス診断をまとめて無効にするには、`dotnet_analyzer_diagnostic.category-Bindings.Practices.severity = none` を指定してください。

診断メッセージはUIカルチャーが `ja` / `ja-JP` の場合に日本語、それ以外は英語になります。生成時のBND001・BND004・BND008は該当ViewModelの生成だけを中止し、Usage診断・ベストプラクティス診断はソース生成を抑止しません。個別の動作は各診断ページを参照してください。

## 単軸仮想スクロール

`SingleAxisVirtualScrollViewModel` と `SingleAxisVirtualScrollView` を組み合わせて、固定サイズの項目を縦または横方向に並べたリストを表示できます。表示に必要な数の項目 Binder だけを生成・再利用するため、項目数が多いリストに適しています。

- **`SingleAxisVirtualScrollViewModel`**：表示する項目とその順序を受け取り、コードからスクロール位置を指定します。
- **`SingleAxisVirtualScrollView`**：`ScrollRect` と項目プレハブを使い、表示範囲に応じて項目 Binder を再利用します。

この2つは組み込みの型なので、スクロール用の `[ViewModel]` クラスを定義する必要はありません。各項目には、通常の ViewModel と View を使用できます。

VContainer による登録にも対応しています。詳しくは [VContainer サポート：単軸仮想スクロールの登録](#単軸仮想スクロールの登録)を参照してください。

### 1. 項目プレハブとスクロール領域を設定する

1. 項目用の Binder プレハブを作成し、**Views** に項目 ViewModel に対応する View を登録します。プレハブの `RectTransform` には、スクロール軸方向に正の固定サイズを設定してください。
2. シーンの Canvas 配下に、Unity 標準の **UI > Scroll View** でスクロール領域を作成します。ルートの **Scroll View** に `ScrollRect` コンポーネントがあり、その下に **Viewport > Content** があります。
3. **Scroll View** を選択し、`ScrollRect` コンポーネントの **Viewport** に子の **Viewport** の `RectTransform`、**Content** にその下の **Content** の `RectTransform` を設定します。標準メニューから作成した場合は通常、設定済みです。同じ `ScrollRect` の **Vertical** または **Horizontal** のどちらか一方だけを有効にします。
4. リスト全体を管理する外側の Binder の **Views** に `SingleAxisVirtualScrollView` を追加します。
5. Binder の Inspector で、その `SingleAxisVirtualScrollView` の **Item Prefab** に項目用 Binder プレハブを、**Scroll Rect** にシーン内の **Scroll View** の `ScrollRect` コンポーネントを割り当てます。`ScrollRect` を項目プレハブへ追加するわけではありません。

#### 設定項目

| 設定項目 | 説明 |
| --- | --- |
| **Item Prefab** | 項目 ViewModel に対応する View を登録した、項目用の Binder プレハブです。 |
| **Spacing** | スクロール方向の項目間隔です。 |
| **Lane Count** | 縦スクロール時の列数、横スクロール時の行数です。既定値の1では従来のリスト表示になります。 |
| **Lane Spacing** | スクロールと直交する方向の列間隔／行間隔です。 |
| **Scroll Rect** | シーン内の Scroll View の `ScrollRect` です。Viewport と Content を設定し、スクロール方向は一方だけを有効にしてください。 |

#### レイアウト上の注意

- スクロール方向の Content のサイズと項目の位置は View が設定するため、それらを上書きする `LayoutGroup` や `ContentSizeFitter` との併用は避けてください。
- グリッドでは、項目プレハブの両軸に正の固定サイズを設定し、Content の幅／高さには全列／全行が収まる値を設定してください。グリッドはスクロールと直交する方向の中央に配置されます。
- 縦スクロールでは左から右へ埋めて次の行へ、横スクロールでは上から下へ埋めて次の列へ進みます。
- 末尾の行／列に空きがある場合も、各項目の列／行位置は変わりません。
- Bind 後はレイアウトのサイズや列数／行数が変わらない前提です。変更する場合は、再度 Bind してください。

### 2. 項目を作成して ViewModel を関連付ける

表示順に項目を作成し、`SingleAxisVirtualScrollViewModel` に渡します。各項目には専用の Publisher を用意し、その Publisher を渡して生成した項目 ViewModel を `Register` します。外側の Binder を項目 ViewModel に直接渡さないでください。

```csharp
// models is a CounterModel[] in display order; binder is the outer Binder.
var publishers = new ScrollItemMvvmPublisher[models.Length];
for (var i = 0; i < publishers.Length; i++)
{
    publishers[i] = ScrollItemMvvmPublisher.Create(out var container);
    container.Register(new CounterViewModel(models[i], publishers[i]));
}

var scrollViewModel = new SingleAxisVirtualScrollViewModel(publishers, binder);
binder.Initialize(scrollViewModel);
_ = binder.RunAsync();
```

1項目に複数の ViewModel を持たせる場合は、その項目の `container` に対して `Register` を複数回呼び出します。項目 ViewModel を外側の Binder に登録する必要はありません。表示時に項目 Binder へ自動的に割り当てられます。

### 3. コードからスクロールする

`ScrollRatio` に代入すると、指定位置へのスクロールを要求できます。0 が上端／左端、1 が下端／右端です。

```csharp
scrollViewModel.ScrollRatio = 0.5f; // Scroll to the middle.
```

値は 0〜1 に制限され、`NaN` は指定できません。取得時はユーザー操作によるスクロールも含め、View から反映された現在位置を返します。View をバインドする前は、最後に要求した位置を保持します。

### 非表示の項目の扱い

項目が非表示になると項目 Binder は別の項目に再利用されますが、項目 ViewModel は保持されます。非表示中のメッセージは配信されないため、再表示時にバインドで復元したい状態は項目 ViewModel に保存してください。

## VContainerサポート（1.19.0以降）

[VContainer](https://github.com/hadashiA/VContainer) を使用する場合は、`RegisterBinder` で Binder と ViewModel をまとめて登録できます。`Initialize` は自動呼び出しされるので、利用側で `await binder.RunAsync()` を実行するか、**Run On Start** を有効にしてください。

`WithViewModel<T>()` は[生成コードによる最適化](#withviewmodel-の生成コードによる最適化)にも対応しています。

### Binder と ViewModel の登録

```csharp
public class GameLifetimeScope : LifetimeScope
{
    [SerializeField] private Binder _binder;

    protected override void Configure(IContainerBuilder builder)
    {
        builder.RegisterInstance(new CounterModel());
        using (var registration = builder.RegisterBinder(_binder))
        {
            registration.WithViewModel<CounterViewModel>().AsSelf();
            // Add more ViewModels to this same registration scope as needed.
        }
    }
}
```

`WithViewModel<T>()` は同じスコープに複数回呼べます。Binder は、そのスコープに追加した ViewModel だけを追加順に受け取り、各 ViewModel には Binder が `IMvvmPublisher` として渡されます。

- 戻り値は VContainer の `RegistrationBuilder` です。`AsSelf`・`As<IViewModel>`・`Keyed`・`WithParameter` などを使用できます。サービスのインターフェイスは自動追加されません。
- ViewModel の Lifetime は既定で `Lifetime.Scoped` です。`WithViewModel<T>(lifetime)` で変更できます。
- **コンテナを Build する前に `using` ブロックを終了**してください。登録はブロック終了時に確定し、例外で抜けた場合もロールバックしません。登録スコープのコピー・ボックス化・`default` での作成・二重破棄は避けてください。
- 複数の Binder を同じコンテナに登録する場合は、`RegisterBinder(binder, keyed: true)` で Binder 自身をキーにできます。

### 単軸仮想スクロールの登録

`WithScrollViewModel<TItem>(getItems, configureItem)` で、`SingleAxisVirtualScrollViewModel` と各項目の ViewModel をまとめて登録できます。Inspector の設定は[単軸仮想スクロール](#単軸仮想スクロール)と同じです。

```csharp
// In LifetimeScope.Configure; _binder is the outer scroll Binder.
builder.RegisterInstance<CounterModel[]>(models);
using (var registration = builder.RegisterBinder(_binder))
{
    registration.WithScrollViewModel<CounterModel>(
        resolver => resolver.Resolve<CounterModel[]>(),
        (itemRegistration, model) =>
        {
            itemRegistration.WithViewModel<CounterViewModel>()
                .WithParameter(model);
        })
        .AsSelf();
}
```

- **`getItems`**：スクロール ViewModel の生成時にコンテナから呼び出され、表示順の `IReadOnlyList<TItem>` を返します。
- **`configureItem`**：各項目の登録を行います。`itemRegistration.WithViewModel<T>()` に `WithParameter` などで項目データを渡します。1項目に複数の ViewModel を登録することもできます。

項目ごとに子コンテナと専用 Publisher が自動作成されるため、`ScrollItemMvvmPublisher.Create` や項目 ViewModel の手動生成は不要です。コールバックへ渡された `itemRegistration` の確定・破棄はライブラリが行うため、利用側で `using` や `Dispose` を追加しないでください。

子コンテナは項目が画面外へ出ても保持され、所有するコンテナの破棄時にまとめて破棄されます。仮想化されるのは項目の表示用 Binder であり、項目 ViewModel の生成ではありません。`AsSelf()` を指定すると、コンテナから `SingleAxisVirtualScrollViewModel` を解決して `ScrollRatio` を操作できます。

### WithViewModel の生成コードによる最適化

Bindings の Source Generator は、ViewModel のコンストラクターを直接呼び出すコードを生成します。`WithViewModel<T>()` による登録ではこの生成コードを使用し、`VContainer.SourceGenerator.dll` 利用時と同様に、コンストラクターをリフレクションで呼び出す処理を省きます。VContainer の Source Generator 自体は不要です。

この最適化は **`WithViewModel<T>()` による登録に限って適用**されます。VContainer の通常の `Register<T>()` などには自動適用されません。

対象は `[ViewModel]` 付きのトップレベルの非ジェネリックな具象クラスで、独自の基底クラス・明示的なコンストラクター・`[Inject]` メンバーを持たない型です。対象外の型は VContainer 標準の生成・インジェクション処理を使用します。

VContainer APIが利用可能であることも条件です。生成する非公開Injectorは、VContainerのパラメーターと正規化したコンストラクター引数名を使ってRequiredメンバーとPublisherを解決し、`OnPostConstruct` を含む生成コンストラクターを呼びます。Lifetime・インターフェイス・キー・パラメーターなどの登録オプションは維持します。

VContainer の Source Generator を併用すると、Bindings の生成コンストラクターが見えず、不正なコンストラクター呼び出しが生成される場合があります。その場合は、ユーザー側の ViewModel 宣言に `[VContainer.InjectIgnore]` を付与してください。

## ライセンス
このライブラリは MIT ライセンスで公開しています。
