

namespace ZXMAK2.Host.Interfaces
{
    // Zero while released. A new capture changes the id even when both
    // transitions happen between consecutive emulated frames.
    public interface ICapturedMouseState : IMouseState
    {
        int CaptureId { get; }
    }

	public interface IMouseState
	{
		int X { get; }
		int Y { get; }
		int Buttons { get; }
	}
}
