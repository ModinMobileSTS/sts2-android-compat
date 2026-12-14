using System.Runtime.CompilerServices;
using Godot;

// Minimal stock callback shapes. Godot owns anchor resolution, resize signals,
// transforms and tween execution; Harmony patches these methods as in the app.
namespace MegaCrit.Sts2.Core.Nodes.Screens.MainMenu
{
    public partial class NMainMenuBg : Control
    {
        public override void _Ready() => GetTree().Root.SizeChanged += OnWindowChange;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnWindowChange() => GetNode<Control>("BgContainer").Scale = Vector2.One * 1.01f;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect
{
    public partial class NCharacterSelectScreenBg : Control
    {
        public override void _Ready() => GetTree().Root.SizeChanged += OnWindowChange;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnWindowChange() => Scale = Vector2.One * 1.1f;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens
{
    public partial class NAncientBgContainer : Control
    {
        public override void _Ready()
        {
            GetTree().Root.SizeChanged += OnWindowChange;
            OnWindowChange();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnWindowChange()
        {
            PivotOffset = Size * 0.5f;
            // Exercise the two extreme framings in addition to the 16:9 one.
            float ratio = Size.X / Size.Y;
            Position = ratio < 1.5f ? new Vector2(-140, 110) : ratio > 2.2f ? new Vector2(330, 40) : new Vector2(0, 40);
            Scale = ratio < 1.5f || ratio > 2.2f ? Vector2.One : Vector2.One * 0.89f;
        }
    }

    public partial class NCardsViewScreen : Control { }

    public partial class NInspectCardScreen : Control
    {
        private Vector2 _cardPosition;
        private float _leftButtonX, _rightButtonX;
        private Tween _openTween;
        public override void _Ready()
        {
            _cardPosition = GetNode<Control>("Card").Position;
            _leftButtonX = GetNode<Control>("LeftArrow").Position.X;
            _rightButtonX = GetNode<Control>("RightArrow").Position.X;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Open()
        {
            Show();
            _openTween?.Kill();
            _openTween = CreateTween().SetParallel();
            _openTween.TweenProperty(GetNode("LeftArrow"), "position:x", _leftButtonX, 0.25).From(_leftButtonX + 100);
            _openTween.TweenProperty(GetNode("RightArrow"), "position:x", _rightButtonX, 0.25).From(_rightButtonX - 100);
        }

        public void Slide()
        {
            _openTween?.Kill();
            _openTween = CreateTween();
            _openTween.TweenProperty(GetNode("Card"), "position", _cardPosition, 0.25).From(_cardPosition + new Vector2(100, 0));
        }

        public void Advance(double seconds) => _openTween.CustomStep(seconds);
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.CardSelection
{
    public partial class NDeckUpgradeSelectScreen : Control { }
    public partial class NDeckTransformSelectScreen : Control { }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary
{
    public partial class NCardLibrary : Control { }
}
namespace MegaCrit.Sts2.Core.Nodes.CommonUi
{
    public partial class NBackButton : Control
    {
        private Vector2 _showPos, _hidePos;
        private Tween _moveTween;
        public bool IsEnabled { get; private set; }

        public override void _Ready()
        {
            GetTree().Root.SizeChanged += OnWindowChange;
            OnWindowChange();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnWindowChange()
        {
            _showPos = new Vector2(-40, GetWindow().ContentScaleSize.Y - 354);
            _hidePos = _showPos - new Vector2(180, 0);
            Position = IsEnabled ? _showPos : _hidePos;
        }

        public void Move(bool enabled)
        {
            IsEnabled = enabled;
            _moveTween?.Kill();
            _moveTween = CreateTween();
            _moveTween.TweenProperty(this, "global_position", enabled ? _showPos : _hidePos, 0.35);
        }

        public void FinishMove()
        {
            if (_moveTween.IsRunning()) _moveTween.CustomStep(1);
        }
    }
}
