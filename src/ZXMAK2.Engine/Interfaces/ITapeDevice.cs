using System;
using System.Collections.Generic;
using ZXMAK2.Model.Tape.Interfaces;
using ZXMAK2.Mvvm;


namespace ZXMAK2.Engine.Interfaces
{
	public interface ITapeDevice
	{
		void Play();
		void Stop();
		void Rewind();
		void Eject();
		void Reset();       // loaded new image
		bool IsPlay { get; }
		bool HasTape { get; }
		int TactsPerSecond { get; }
		// Tape periods use the Z80 timebase, including WAV/CSW imports. The
		// active machine profile supplies a factor when it advances Cpu.Tact
		// in another domain (BaseConf is explicitly 8).
		int TapePulseClockMultiplier { get; }
		List<ITapeBlock> Blocks { get; }
		event EventHandler TapeStateChanged;
		event EventHandler TapeEjected;
		int CurrentBlock { get; set; }
		int Position { get; }
		bool UseTraps { get; set; }
		bool UseAutoPlay { get; set; }
		ICommand ViewCommand { get; }
	}
}
