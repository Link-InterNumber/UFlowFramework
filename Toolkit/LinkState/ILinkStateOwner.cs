using System;

namespace PowerCellStudio
{
   public interface ILinkStateOwner : IDisposable
   {
      public int StateIndex { get; set; }
   }
}