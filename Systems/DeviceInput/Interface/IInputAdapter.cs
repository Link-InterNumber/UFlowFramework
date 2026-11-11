namespace PowerCellStudio
{
    public interface IInputAdapter<TKey>
    {
        InputStack<TKey> inputStack { get; }
    }
}