using C7.Textures;
using C7GameData;
using Godot;

public static class SpriteUtils {
	public static (Sprite2D unitSprite, Sprite2D unitTintSprite) GetUnitSprites(Game game, MapUnit unit) {
		var unitSprite = new Sprite2D();
		var unitTintSprite = new Sprite2D();
		UpdateUnitSprites(game, unit, unitSprite, unitTintSprite);
		return (unitSprite, unitTintSprite);
	}

	public static void UpdateUnitSprites(Game game, MapUnit unit, Sprite2D sprite, Sprite2D tint) {
		var (baseFrame, tintFrame) = game.animationController.civ3AnimData.GetAnimationFrameAndTintTextures(unit);
		sprite.Texture = baseFrame;
		tint.Texture = tintFrame;
		tint.Material = PlayerTextureUtil.GetShaderMaterialForUnit(unit.owner.GetPlayerColor());
	}
}
