// hello new note.hello "Some text"   writes a .hello document
// hello show note.hello              prints one
switch (args)
{
    case ["new", var file, .. var words]:
        File.WriteAllText(file, string.Join(' ', words) + Environment.NewLine);
        Console.WriteLine($"Created {file}");
        return 0;
    case ["show", var file] when File.Exists(file):
        Console.Write(File.ReadAllText(file));
        return 0;
    case ["show", var file]:
        Console.Error.WriteLine($"{file} does not exist.");
        return 1;
    default:
        Console.Error.WriteLine("Usage: hello new <file> [text] | hello show <file>");
        return 2;
}
