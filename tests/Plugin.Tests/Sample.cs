namespace AliceGearAssistant.Tests
{
    sealed class Sample : SampleBase { public string Text => "字"; public static int Count = 3; public bool Is(string s) => s == Text; }
}
