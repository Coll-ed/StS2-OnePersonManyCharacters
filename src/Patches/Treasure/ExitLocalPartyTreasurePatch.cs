namespace OnePersonManyCharacters;

internal static class ExitLocalPartyTreasurePatch
{
	internal static void Postfix()
	{
		LocalPartyTreasureCoordinator.Reset();
	}
}
