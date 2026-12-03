using Vintagestory.API.Common.Entities;
namespace Jaunt.Entities
{
	//Marker for tasks that may run while the creature is not grounded
	//The task gate on EntityFlyingAgent uses this
	public interface IJauntFlightTask
	{
	}
	public interface IJauntTargetSource
	{
		Entity CurrentTarget { get; }
	}
}
