use std::ffi::{c_void, CString};
use std::process::exit;
use std::ptr::null_mut;
use std::time::Instant;

type Handle = *mut c_void;
type Object = *mut *const usize;

const D3D_DRIVER_TYPE_HARDWARE: u32 = 1;
const D3D11_CREATE_DEVICE_BGRA_SUPPORT: u32 = 0x20;
const D3D11_SDK_VERSION: u32 = 7;
const DXGI_FORMAT_B8G8R8A8_UNORM: u32 = 87;
const DXGI_USAGE_RENDER_TARGET_OUTPUT: u32 = 0x20;
const DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL: u32 = 3;
const DXGI_ALPHA_MODE_PREMULTIPLIED: u32 = 1;
const DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT: u32 = 64;
const ENUM_CURRENT_SETTINGS: u32 = 0xffff_ffff;
const FRAMES: u32 = 120;
const FALLBACK_REFRESH_RATE: u32 = 60;
const WAIT_TIMEOUT: u32 = 0x102;
const FRAME_PATIENCE_MILLISECONDS: u32 = 1000;
const NO_SWAPCHAIN: i32 = 2;
const NEVER_SIGNALLED: i32 = 3;

const QUERY_INTERFACE: usize = 0;
const GET_PARENT: usize = 6;
const GET_ADAPTER: usize = 7;
const PRESENT: usize = 8;
const CREATE_SWAP_CHAIN_FOR_COMPOSITION: usize = 24;
const GET_FRAME_LATENCY_WAITABLE_OBJECT: usize = 33;

#[repr(C)]
struct Guid {
    data1: u32,
    data2: u16,
    data3: u16,
    data4: [u8; 8],
}

const IID_IDXGIDEVICE: Guid = Guid {
    data1: 0x54ec_77fa,
    data2: 0x1377,
    data3: 0x44e6,
    data4: [0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c],
};
const IID_IDXGIFACTORY2: Guid = Guid {
    data1: 0x50c8_3a1c,
    data2: 0xe072,
    data3: 0x4c48,
    data4: [0x87, 0xb0, 0x36, 0x30, 0xfa, 0x36, 0xa6, 0xd0],
};
const IID_IDXGISWAPCHAIN2: Guid = Guid {
    data1: 0xa8be_2ac4,
    data2: 0x199f,
    data3: 0x4946,
    data4: [0xb3, 0x31, 0x79, 0x59, 0x9f, 0xb9, 0x8d, 0xe7],
};

#[repr(C)]
struct SwapChainDesc {
    width: u32,
    height: u32,
    format: u32,
    stereo: i32,
    sample_count: u32,
    sample_quality: u32,
    usage: u32,
    buffer_count: u32,
    scaling: u32,
    swap_effect: u32,
    alpha_mode: u32,
    flags: u32,
}

#[repr(C)]
struct DevMode {
    device_name: [u16; 32],
    spec_version: u16,
    driver_version: u16,
    size: u16,
    driver_extra: u16,
    fields: u32,
    position: [i32; 2],
    display_orientation: u32,
    display_fixed_output: u32,
    color: i16,
    duplex: i16,
    y_resolution: i16,
    tt_option: i16,
    collate: i16,
    form_name: [u16; 32],
    log_pixels: u16,
    bits_per_pel: u32,
    pels_width: u32,
    pels_height: u32,
    display_flags: u32,
    display_frequency: u32,
    rest: [u32; 8],
}

type CreateDevice = unsafe extern "system" fn(
    *mut c_void,
    u32,
    *mut c_void,
    u32,
    *const u32,
    u32,
    u32,
    *mut Object,
    *mut u32,
    *mut Object,
) -> i32;

#[link(name = "kernel32")]
extern "system" {
    fn LoadLibraryA(name: *const i8) -> Handle;
    fn GetProcAddress(module: Handle, name: *const i8) -> *mut c_void;
    fn WaitForSingleObject(handle: Handle, milliseconds: u32) -> u32;
}

#[link(name = "user32")]
extern "system" {
    fn EnumDisplaySettingsW(device: *const u16, mode: u32, devmode: *mut DevMode) -> i32;
}

unsafe fn method<F: Copy>(object: Object, index: usize) -> F {
    std::mem::transmute_copy(&*(*object).add(index))
}

unsafe fn query(object: Object, iid: &Guid) -> Option<Object> {
    let call: unsafe extern "system" fn(Object, *const Guid, *mut Object) -> i32 =
        method(object, QUERY_INTERFACE);
    let mut result = null_mut();
    (call(object, iid, &mut result) >= 0 && !result.is_null()).then_some(result)
}

unsafe fn device() -> Option<Object> {
    let library = CString::new("d3d11.dll").ok()?;
    let entry = CString::new("D3D11CreateDevice").ok()?;
    let create = GetProcAddress(LoadLibraryA(library.as_ptr()), entry.as_ptr());
    if create.is_null() {
        return None;
    }
    let create: CreateDevice = std::mem::transmute(create);
    let mut device = null_mut();
    let created = create(
        null_mut(),
        D3D_DRIVER_TYPE_HARDWARE,
        null_mut(),
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        std::ptr::null(),
        0,
        D3D11_SDK_VERSION,
        &mut device,
        null_mut(),
        null_mut(),
    );
    (created >= 0).then_some(device)
}

unsafe fn waitable_swapchain(device: Object) -> Option<(Object, Handle)> {
    let dxgi = query(device, &IID_IDXGIDEVICE)?;
    let get_adapter: unsafe extern "system" fn(Object, *mut Object) -> i32 =
        method(dxgi, GET_ADAPTER);
    let mut adapter = null_mut();
    if get_adapter(dxgi, &mut adapter) < 0 {
        return None;
    }
    let get_parent: unsafe extern "system" fn(Object, *const Guid, *mut Object) -> i32 =
        method(adapter, GET_PARENT);
    let mut factory = null_mut();
    if get_parent(adapter, &IID_IDXGIFACTORY2, &mut factory) < 0 {
        return None;
    }

    let desc = SwapChainDesc {
        width: 64,
        height: 64,
        format: DXGI_FORMAT_B8G8R8A8_UNORM,
        stereo: 0,
        sample_count: 1,
        sample_quality: 0,
        usage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
        buffer_count: 2,
        scaling: 0,
        swap_effect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
        alpha_mode: DXGI_ALPHA_MODE_PREMULTIPLIED,
        flags: DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT,
    };
    let create: unsafe extern "system" fn(
        Object,
        Object,
        *const SwapChainDesc,
        *mut c_void,
        *mut Object,
    ) -> i32 = method(factory, CREATE_SWAP_CHAIN_FOR_COMPOSITION);
    let mut swapchain = null_mut();
    if create(factory, device, &desc, null_mut(), &mut swapchain) < 0 {
        return None;
    }

    let waitable = query(swapchain, &IID_IDXGISWAPCHAIN2)?;
    let latency: unsafe extern "system" fn(Object) -> Handle =
        method(waitable, GET_FRAME_LATENCY_WAITABLE_OBJECT);
    Some((swapchain, latency(waitable)))
}

fn refresh_rate() -> u32 {
    let mut mode: DevMode = unsafe { std::mem::zeroed() };
    mode.size = std::mem::size_of::<DevMode>() as u16;
    let found = unsafe { EnumDisplaySettingsW(std::ptr::null(), ENUM_CURRENT_SETTINGS, &mut mode) };
    if found != 0 && mode.display_frequency > 1 {
        mode.display_frequency
    } else {
        FALLBACK_REFRESH_RATE
    }
}

fn main() {
    let Some((swapchain, latency)) =
        (unsafe { device().and_then(|device| waitable_swapchain(device)) })
    else {
        println!("no-swapchain");
        exit(NO_SWAPCHAIN);
    };

    let present: unsafe extern "system" fn(Object, u32, u32) -> i32 =
        unsafe { method(swapchain, PRESENT) };
    let start = Instant::now();
    for _ in 0..FRAMES {
        if unsafe { WaitForSingleObject(latency, FRAME_PATIENCE_MILLISECONDS) } == WAIT_TIMEOUT {
            println!("never-signalled");
            exit(NEVER_SIGNALLED);
        }
        unsafe { present(swapchain, 1, 0) };
    }
    let rate = f64::from(FRAMES) / start.elapsed().as_secs_f64();

    println!(
        "frames_per_second={rate:.0} refresh_rate={}",
        refresh_rate()
    );
}
