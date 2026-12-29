using OurSky.Annotations;
using OurSky.Capture;
using OurSky.Sessions;
using Xunit;

namespace OurSky.Tests.Unit;

public class AnnotationOverlayLayerTests
{
    [Fact]
    public void AnnotationShapes_ApplyChangesOnlyWhenNeeded()
    {
        var marks = new AnnotationRect[]
        {
            new("a", "A", 10, 10, 40, 20, AnnotationCoordinateUnit.ImagePixels)
        };
        Assert.Same(marks, AnnotationShapes.Apply(marks, AnnotationShape.Rectangle));
        var circled = AnnotationShapes.Apply(marks, AnnotationShape.Circle);
        Assert.Equal(AnnotationShape.Circle, circled[0].Shape);
        Assert.Equal("圈", AnnotationShapes.Describe(AnnotationShape.Circle));
        Assert.Equal("箭头", AnnotationShapes.Describe(AnnotationShape.Arrow));
        Assert.Equal("便签", AnnotationShapes.Describe(AnnotationShape.Note));
        var noted = AnnotationShapes.Apply(marks, AnnotationShape.Note);
        Assert.Equal(AnnotationShape.Note, noted[0].Shape);
    }

    [Fact]
    public void AnnotationLayer_KeepsSourceAndTransform()
    {
        var set = new AnnotationSet(
            SessionId.New(),
            TurnId.New(),
            new SourceId("display:1"),
            3,
            [new AnnotationRect("x", "X", 1, 2, 3, 4, AnnotationCoordinateUnit.ImagePixels) { Shape = AnnotationShape.Arrow }]);
        var layer = new AnnotationLayer(set, CoordinateTransform.Identity);
        Assert.Equal("display:1", layer.Set.SourceId.Value);
        Assert.Equal(AnnotationShape.Arrow, layer.Set.Rectangles[0].Shape);
        Assert.Equal(CoordinateTransform.Identity, layer.Transform);
    }
}
