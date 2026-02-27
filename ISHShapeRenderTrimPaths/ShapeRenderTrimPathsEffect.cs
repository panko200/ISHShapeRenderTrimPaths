using SkiaSharp;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Numerics;
using System.Windows.Media;
using Iyahon_ShapeCore;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.DXGI;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Controls;
using YukkuriMovieMaker.Exo;
using YukkuriMovieMaker.Player.Video;
using YukkuriMovieMaker.Plugin.Effects;

namespace ISHShapeRenderTrimPaths
{
    public enum TrimMode { Simultaneously, Sequentially }
    [VideoEffect("ISH 3. 描画: パスのトリミング", ["シェイプISH"], ["Trim", "Paths"])]
    internal class ShapeRenderTrimPathsEffect : VideoEffectBase
    {
        public override string Label => "ISH 3. 描画: パスのトリミング"; 
        
        [Display(GroupName = "トリミング", Name = "開始", Description = "パスの描画開始位置(%)")]
        [AnimationSlider("F1", "%", 0.0f, 100.0f)]
        public Animation Start { get; } = new Animation(0.0f, 0.0f, 100.0f); 

        [Display(GroupName = "トリミング", Name = "終了", Description = "パスの描画終了位置(%)")]
        [AnimationSlider("F1", "%", 0.0f, 100.0f)]
        public Animation End { get; } = new Animation(100.0f, 0.0f, 100.0f); 

        [Display(GroupName = "トリミング", Name = "オフセット")]
        [AnimationSlider("F0", "°", -360.0f, 360.0f)]
        public Animation Offset { get; } = new Animation(0.0f, -100000.0f, 100000.0f); 
        
        [Display(GroupName = "トリミング", Name = "複数のパス")]
        [EnumComboBox]
        public TrimMode TrimMode { get => _trimMode; set => Set(ref _trimMode, value); }
        private TrimMode _trimMode = TrimMode.Simultaneously; 
        
        [Display(GroupName = "線の設定", Name = "線の太さ")]
        [AnimationSlider("F1", "px", 1.0f, 100.0f)]
        public Animation StrokeWidth { get; } = new Animation(5.0f, 1.0f, 500.0f); 
        
        [Display(GroupName = "線の設定", Name = "角を丸める")]
        [ToggleSlider]
        public bool RoundCap { get => _roundCap; set => Set(ref _roundCap, value); }
        private bool _roundCap = true; 
        
        [Display(GroupName = "線の設定", Name = "線の色")]
        [ColorPicker]
        public System.Windows.Media.Color LineColor { get => _lineColor; set => Set(ref _lineColor, value); }
        private System.Windows.Media.Color _lineColor = System.Windows.Media.Colors.White;

        public override IEnumerable<string> CreateExoVideoFilters(int keyFrameIndex, ExoOutputDescription exoOutputDescription) => [];
        public override IVideoEffectProcessor CreateVideoEffect(IGraphicsDevicesAndContext devices) => new ShapeRenderTrimPathsProcessor(devices, this);
        protected override IEnumerable<IAnimatable> GetAnimatables() => [Start, End, Offset, StrokeWidth];
    }

    internal class ShapeRenderTrimPathsProcessor : IVideoEffectProcessor
    {
        private readonly IGraphicsDevicesAndContext _devices;
        private readonly ShapeRenderTrimPathsEffect _item;
        private ID2D1Image? _input;
        private AffineTransform2D? _mapTransformEffect;
        private ID2D1Bitmap? _outD2DBitmap;
        private ID2D1Image? _transformOutput;
        private bool _isEffectReady = false;

        public ShapeRenderTrimPathsProcessor(IGraphicsDevicesAndContext devices, ShapeRenderTrimPathsEffect item)
        {
            _devices = devices; _item = item;
            _mapTransformEffect = new AffineTransform2D(_devices.DeviceContext);
            _transformOutput = _mapTransformEffect.Output;
        }

        public ID2D1Image Output => (_isEffectReady && _transformOutput != null) ? _transformOutput : (_input ?? throw new NullReferenceException());
        public void SetInput(ID2D1Image? input) { _input = input; }

        public DrawDescription Update(EffectDescription desc)
        {
            _isEffectReady = false;
            if (_input == null) return desc.DrawDescription;

            var dc = _devices.DeviceContext;
            var frame = desc.ItemPosition.Frame;
            var layer = desc.Layer;

            float start = (float)_item.Start.GetValue(frame, desc.ItemDuration.Frame, desc.FPS) / 100f;
            float end = (float)_item.End.GetValue(frame, desc.ItemDuration.Frame, desc.FPS) / 100f;
            float offset = (float)_item.Offset.GetValue(frame, desc.ItemDuration.Frame, desc.FPS) / 360f;
            float strokeWidth = (float)_item.StrokeWidth.GetValue(frame, desc.ItemDuration.Frame, desc.FPS);
            TrimMode trimMode = _item.TrimMode;
            bool roundCap = _item.RoundCap;
            var c = _item.LineColor;
            SKColor solidColor = new SKColor(c.R, c.G, c.B, c.A);

            // マネージャーから完成したパスを取得
            using var path = ShapeManager.GetPath(layer, frame);
            if (path == null) return desc.DrawDescription;

            Vortice.RawRectF rawBounds;
            try { rawBounds = dc.GetImageLocalBounds(_input); } catch { return desc.DrawDescription; }

            int left = (int)Math.Floor(rawBounds.Left);
            int top = (int)Math.Floor(rawBounds.Top);
            int width = (int)Math.Ceiling(rawBounds.Right) - left;
            int height = (int)Math.Ceiling(rawBounds.Bottom) - top;
            if (width <= 0 || height <= 0) return desc.DrawDescription;

            var pathBounds = path.Bounds;
            float minX = Math.Min(0, pathBounds.Left);
            float minY = Math.Min(0, pathBounds.Top);
            float maxX = Math.Max(width, pathBounds.Right);
            float maxY = Math.Max(height, pathBounds.Bottom);

            int pad = (int)Math.Ceiling(strokeWidth) + 10;
            int outW = (int)Math.Ceiling(maxX - minX) + pad * 2;
            int outH = (int)Math.Ceiling(maxY - minY) + pad * 2;

            float drawOffsetX = -minX + pad;
            float drawOffsetY = -minY + pad;

            using var outBitmap = new SKBitmap(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(outBitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(drawOffsetX, drawOffsetY);

            using var paint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = strokeWidth,
                Color = solidColor,
                StrokeCap = roundCap ? SKStrokeCap.Round : SKStrokeCap.Butt,
                StrokeJoin = roundCap ? SKStrokeJoin.Round : SKStrokeJoin.Miter,
            };

            // パスの計算
            float s = (start + offset) % 1.0f; if (s < 0) s += 1.0f;
            float e = (end + offset) % 1.0f; if (e < 0) e += 1.0f;
            bool split = s > e && (end - start < 1.0f);
            if (Math.Abs(end - start) >= 1.0f) { s = 0f; e = 1f; split = false; }

            using var measure = new SKPathMeasure(path, forceClosed: false);
            List<float> allLengths = new List<float>();
            float totalLength = 0;

            do
            {
                allLengths.Add(measure.Length);
                totalLength += measure.Length;
            } while (measure.NextContour());

            // 描画
            measure.SetPath(path, forceClosed: false);
            int idx = 0;
            float currentOffset = 0f;

            do
            {
                float len = allLengths[idx];
                if (trimMode == TrimMode.Simultaneously)
                {
                    using var trimPath = new SKPath();
                    if (!split) measure.GetSegment(len * s, len * e, trimPath, true);
                    else
                    {
                        measure.GetSegment(len * s, len, trimPath, true);
                        measure.GetSegment(0, len * e, trimPath, true);
                    }
                    canvas.DrawPath(trimPath, paint);
                }
                else
                {
                    float totalStart = totalLength * s;
                    float totalEnd = totalLength * e;
                    float pathStart = currentOffset;
                    float pathEnd = currentOffset + len;

                    void DrawOverlap(float reqStart, float reqEnd)
                    {
                        float overlapStart = Math.Max(reqStart, pathStart);
                        float overlapEnd = Math.Min(reqEnd, pathEnd);
                        if (overlapStart < overlapEnd)
                        {
                            using var trimPath = new SKPath();
                            measure.GetSegment(overlapStart - pathStart, overlapEnd - pathStart, trimPath, true);
                            canvas.DrawPath(trimPath, paint);
                        }
                    }

                    if (!split) DrawOverlap(totalStart, totalEnd);
                    else
                    {
                        DrawOverlap(totalStart, totalLength);
                        DrawOverlap(0, totalEnd);
                    }
                    currentOffset += len;
                }
                idx++;
            } while (measure.NextContour());

            _outD2DBitmap?.Dispose();
            _outD2DBitmap = dc.CreateBitmap(new SizeI(outW, outH), outBitmap.GetPixels(), outBitmap.RowBytes, new BitmapProperties(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));

            if (_mapTransformEffect != null && _outD2DBitmap != null)
            {
                _mapTransformEffect.SetInput(0, _outD2DBitmap, true);
                _mapTransformEffect.TransformMatrix = Matrix3x2.CreateTranslation(left - drawOffsetX, top - drawOffsetY);
                _isEffectReady = true;
            }

            return desc.DrawDescription;
        }

        public void ClearInput() { _input = null; _isEffectReady = false; _mapTransformEffect?.SetInput(0, null, true); }
        public void Dispose()
        {
            _transformOutput?.Dispose(); _transformOutput = null; _mapTransformEffect?.Dispose(); _mapTransformEffect = null;
            _outD2DBitmap?.Dispose(); _outD2DBitmap = null;
        }
    }
}