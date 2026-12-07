using OpenGoTo.Core.Camera.Video;

namespace OpenGoTo.Tests;

public class VideoCaptureTests
{
    [Fact]
    public void V4l2_structs_and_ioctl_numbers_are_the_kernels()
    {
        // From linux/videodev2.h on 64-bit Linux (x86_64 and arm64 agree).
        var sizes = V4l2Native.Sizes;
        Assert.Equal(104, sizes["v4l2_capability"]);
        Assert.Equal(64, sizes["v4l2_fmtdesc"]);
        Assert.Equal(208, sizes["v4l2_format"]);
        Assert.Equal(20, sizes["v4l2_requestbuffers"]);
        Assert.Equal(88, sizes["v4l2_buffer"]);
        Assert.Equal(204, sizes["v4l2_streamparm"]);
        Assert.Equal(8, sizes["v4l2_control"]);
        Assert.Equal(68, sizes["v4l2_queryctrl"]);
        Assert.Equal(44, sizes["v4l2_frmsizeenum"]);
        Assert.Equal(52, sizes["v4l2_frmivalenum"]);

        Assert.Equal(0x80685600u, V4l2Native.VIDIOC_QUERYCAP);
        Assert.Equal(0xC0405602u, V4l2Native.VIDIOC_ENUM_FMT);
        Assert.Equal(0xC0D05605u, V4l2Native.VIDIOC_S_FMT);
        Assert.Equal(0xC0145608u, V4l2Native.VIDIOC_REQBUFS);
        Assert.Equal(0xC0585609u, V4l2Native.VIDIOC_QUERYBUF);
        Assert.Equal(0xC058560Fu, V4l2Native.VIDIOC_QBUF);
        Assert.Equal(0xC0585611u, V4l2Native.VIDIOC_DQBUF);
        Assert.Equal(0x40045612u, V4l2Native.VIDIOC_STREAMON);
        Assert.Equal(0x40045613u, V4l2Native.VIDIOC_STREAMOFF);
        Assert.Equal(0xC0CC5616u, V4l2Native.VIDIOC_S_PARM);
        Assert.Equal(0xC008561Bu, V4l2Native.VIDIOC_G_CTRL);
        Assert.Equal(0xC008561Cu, V4l2Native.VIDIOC_S_CTRL);
        Assert.Equal(0xC0445624u, V4l2Native.VIDIOC_QUERYCTRL);
        Assert.Equal(0xC02C564Au, V4l2Native.VIDIOC_ENUM_FRAMESIZES);
        Assert.Equal(0xC034564Bu, V4l2Native.VIDIOC_ENUM_FRAMEINTERVALS);

        Assert.Equal(0x47504A4Du, V4l2Native.PixMjpg);
        Assert.Equal(0x56595559u, V4l2Native.PixYuyv);
    }

    [Fact]
    public void The_cameras_can_be_listed()
    {
        // Lists only (no camera is opened): this checks the native interop loads and runs here.
        // A machine with no camera, like CI, gives an empty list.
        if (!VideoDevices.Supported) return;
        var devices = VideoDevices.List();
        Assert.All(devices, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Id));
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
        });
    }
}
