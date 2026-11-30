namespace OnePersonManyCharacters;

internal static class EmptyLocalPartyTreasurePatch
{
	internal static void Postfix()
	{
		LocalPartyTreasureCoordinator.Reset();
	}
}
