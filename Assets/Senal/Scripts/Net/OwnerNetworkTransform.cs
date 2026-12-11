using Unity.Netcode.Components;
using UnityEngine;

namespace Senal
{
    /// <summary>NetworkTransform donde manda el dueño (cada jugador mueve su personaje).</summary>
    [DisallowMultipleComponent]
    public class OwnerNetworkTransform : NetworkTransform
    {
        protected override bool OnIsServerAuthoritative() => false;
    }
}
