// 反编译源码里的 Godot 嵌套类型没带外层限定名（例如 InternalMode、MouseFilterEnum）。
// 这些类型在 GodotSharp 里都是某个类的嵌套枚举/委托，用 using static 让裸名重新可解析。
// 只在确实需要的地方生效，避免全局污染其它工程。
global using static Godot.Control;
global using static Godot.GodotObject;
global using static Godot.Node;
global using static Godot.OptionButton;
global using static Godot.PackedScene;
global using static Godot.ScrollContainer;
global using static Godot.TextServer;
global using static Godot.TextureRect;
