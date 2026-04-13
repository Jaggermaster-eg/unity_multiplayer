
using Mirror;
using UnityEngine;
using System.Collections;

public class PlayerShooting : NetworkBehaviour
{

    [SerializeField] private GameObject hudPrefab;
    private PlayerHUD hud;
     
    [Header("Audio")]
    [SerializeField] private AudioSource audioSource;

    [Header("Setup")]
    public WeaponData[] loadout; 
    public Transform weaponHolder; 
    
    [Header("State")]
    [SyncVar(hook = nameof(OnWeaponChanged))] 
    private int currentWeaponIndex = -1;

    // СИНХРОННЫЙ СПИСОК ПАТРОНОВ (для каждой пушки)
    public readonly SyncList<int> ammoInventory = new SyncList<int>();

    private WeaponData currentWeapon;
    private float nextFireTime;
    public Recoil recoilScript; 

    [SyncVar] public bool isReloading = false; // Должно быть SyncVar

    [SerializeField] private GameObject hitEffectPrefab;

    public WeaponData CurrentWeapon => currentWeapon;
    public int CurrentAmmo => ammoInventory[currentWeaponIndex];
    public event System.Action<WeaponData, int> OnWeaponChangedEvent;
    public event System.Action<int, int> OnAmmoChangedEvent;

    private bool isInitialized = false;

    public void InitializeState()
    {
        if (isInitialized) return;
        if (currentWeaponIndex < 0) return;
        if (ammoInventory.Count == 0) return;

        isInitialized = true;

        currentWeapon = loadout[currentWeaponIndex];

        int ammo = ammoInventory[currentWeaponIndex];

        Debug.Log("InitializeState called");

        OnWeaponChangedEvent?.Invoke(currentWeapon, ammo);
    }

    public override void OnStartClient()
    {
        base.OnStartClient();

        // Ждём один кадр, чтобы SyncVars точно применились
        StartCoroutine(DelayedInit());
    }

    private IEnumerator DelayedInit()
    {
        yield return null;

        InitializeState();
    }

    // Инициализация на сервере
    public override void OnStartServer()
    {
        foreach (var weapon in loadout)
        {
            ammoInventory.Add(weapon.maxAmmo);
        }
        currentWeaponIndex = 0; // Даем первое оружие
    }

    public override void OnStartLocalPlayer()
    {
        GameObject hudObj = Instantiate(hudPrefab);
        PlayerHUD hud = hudObj.GetComponentInChildren<PlayerHUD>();

        var uiController = gameObject.AddComponent<PlayerUIController>();

        uiController.Init(
            hud,
            GetComponent<PlayerHealth>(),
            this
        );

        ammoInventory.Callback += OnAmmoInventoryChanged;

        InitializeState();
    }

    private IEnumerator InitHUDDelayed()
    {
        yield return new WaitUntil(() => currentWeaponIndex != -1);
        yield return new WaitUntil(() => ammoInventory.Count > 0);

        Debug.Log("HUD INIT вручную");

        currentWeapon = loadout[currentWeaponIndex];

        int ammo = ammoInventory[currentWeaponIndex];

        OnWeaponChangedEvent?.Invoke(currentWeapon, ammo);
    }

    void UpdateWeaponVisuals(int index)
    {
        if (index < 0 || index >= loadout.Length) return;
        
        currentWeapon = loadout[index];

        // Модель пушки меняем ДЛЯ ВСЕХ (чтобы мы видели пушки друг друга)
        foreach (Transform child in weaponHolder) Destroy(child.gameObject);
        if (currentWeapon.visualPrefab != null)
        {
            Instantiate(currentWeapon.visualPrefab, weaponHolder);
        }

        // А вот HUD обновляем ТОЛЬКО ДЛЯ СЕБЯ
        if (isLocalPlayer)
        {
            int ammo = ammoInventory[index];
            OnWeaponChangedEvent?.Invoke(currentWeapon, ammo);
        }
    }

    // Вызывается автоматически у клиента, когда патроны меняются на сервере
    void OnAmmoInventoryChanged(SyncList<int>.Operation op, int index, int oldItem, int newItem)
    {
        if (isLocalPlayer && index == currentWeaponIndex)
        {
            OnAmmoChangedEvent?.Invoke(newItem, loadout[index].maxAmmo);
        }
    }

    void Update()
    {
        if (!isLocalPlayer || currentWeapon == null) return;
        if (isReloading) return;

        // Стрельба
        if (Input.GetButton("Fire1") && Time.time >= nextFireTime)
        {
            if (ammoInventory[currentWeaponIndex] > 0)
                Shoot();
            else if (Input.GetButtonDown("Fire1"))
                PlayEmptySound();
        }

        if (Input.GetKeyDown(KeyCode.R) && ammoInventory[currentWeaponIndex] < currentWeapon.maxAmmo)
            CmdReload();

        if (Input.GetKeyDown(KeyCode.Alpha1)) CmdChangeWeapon(0);
        if (Input.GetKeyDown(KeyCode.Alpha2)) CmdChangeWeapon(1);
    }

    private void Shoot()
    {
        nextFireTime = Time.time + currentWeapon.fireRate;
        if (recoilScript != null) recoilScript.FireRecoil(currentWeapon);

        if (audioSource != null && currentWeapon.shootSound != null)
            audioSource.PlayOneShot(currentWeapon.shootSound, currentWeapon.volume);

        Camera cam = Camera.main;
        CmdShoot(cam.transform.position, cam.transform.forward);
    }

    [Command]
    void CmdShoot(Vector3 origin, Vector3 direction)
    {
        if (ammoInventory[currentWeaponIndex] <= 0 || isReloading) return;

        // Уменьшаем патроны в сетевом списке
        ammoInventory[currentWeaponIndex]--;

        RpcPlayShootSound();

        if (Physics.Raycast(origin, direction, out RaycastHit hit, currentWeapon.range))
        {
            PlayerHealth targetHealth = hit.transform.GetComponent<PlayerHealth>();
            if (targetHealth != null)
            {
                targetHealth.TakeDamage(currentWeapon.damage);
                RpcShowHitEffect(hit.point, hit.normal, Color.red);
            }
            else
            {
                Color surfaceColor = Color.gray;
                if (hit.collider.GetComponent<Renderer>() != null)
                    surfaceColor = hit.collider.GetComponent<Renderer>().material.color;
                
                RpcShowHitEffect(hit.point, hit.normal, surfaceColor);
            }
        }
    }

    [Command]
    void CmdReload()
    {
        if (isReloading) return;
        StartCoroutine(ReloadCoroutine());
    }

    private IEnumerator ReloadCoroutine()
    {
        isReloading = true;
        yield return new WaitForSeconds(loadout[currentWeaponIndex].reloadTime);
        
        ammoInventory[currentWeaponIndex] = loadout[currentWeaponIndex].maxAmmo;
        isReloading = false;
    }

    [Command]
    void CmdChangeWeapon(int index)
    {
        if (index < 0 || index >= loadout.Length) return;
        currentWeaponIndex = index;
    }

    void OnWeaponChanged(int oldIndex, int newIndex)
    {
        UpdateWeaponVisuals(newIndex);
    }

    [ClientRpc]
    void RpcPlayShootSound()
    {
        // ВАЖНО: Нам не нужно проигрывать звук еще раз для того, кто выстрелил,
        // потому что он уже услышал его в методе Shoot() локально.
        if (isLocalPlayer) return;

        if (audioSource != null && currentWeapon != null && currentWeapon.shootSound != null)
        {
            audioSource.PlayOneShot(currentWeapon.shootSound, currentWeapon.volume);
        }
    }

    void PlayEmptySound()
    {
        // Звук пустой обоймы проигрываем ТОЛЬКО локально (другим игрокам это слышать необязательно)
        if (audioSource != null && currentWeapon.emptySound != null)
        {
            // Сбрасываем питч в 1, чтобы он звучал как в оригинале, 
            // или ставим очень маленький разброс
            audioSource.pitch = 1.0f; 
            audioSource.PlayOneShot(currentWeapon.emptySound, currentWeapon.volume);
        }
    }

    [ClientRpc]
    void RpcShowHitEffect(Vector3 pos, Vector3 normal, Color effectColor)
    {
        if (hitEffectPrefab != null)
        {
            GameObject effect = Instantiate(hitEffectPrefab, pos, Quaternion.LookRotation(normal));
            
            // Получаем систему частиц из префаба
            ParticleSystem ps = effect.GetComponent<ParticleSystem>();
            if (ps != null)
            {
                var main = ps.main;
                main.startColor = effectColor; // Устанавливаем цвет частиц
            }
            
            Destroy(effect, 2f); // Удаляем эффект через 2 сек
        }
    }

}

